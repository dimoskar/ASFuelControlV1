using System;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using Exedron.Invoicing.Core;
using Exedron.Invoicing.Core.Models;
using Exedron.Invoicing.Adapters;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

internal static partial class Program
{
    private static void HeatingAllowance(string culture)
    {
        foreach (var code in new[] { "30", "31" })
        foreach (var type in new[] { "1.1", "1.4", "1.6", "11.1" })
            Test(culture + " heating category " + type + " / fuel " + code, () =>
                CheckHeatingPayloads(HeatingModel(type, code), true));

        foreach (var code in new[] { "30", "31" })
        foreach (var type in new[] { "5.1", "5.2", "11.4" })
        {
            void CheckCredit()
            {
                var credit = HeatingModel(type, code);
                credit.CounterPart.Address.Street = null;
                CheckHeatingPayloads(credit, true, false);
            }
            Test(culture + " financial heating credit " + type + " / fuel " + code, CheckCredit);
        }
        void CheckExplicitDeliveryCredit()
        {
            var credit = HeatingModel("5.2", "30");
            credit.InvoiceHeader.DeliveryNote = true;
            CheckHeatingPayloads(credit, true);
            credit.CounterPart.Address.Street = null;
            void BuildDelivery()
            {
                WorkflowInvoiceXml.BuildForDirectMyData(credit);
            }
            Throws<ProviderInvoiceValidationException>(BuildDelivery);
        }
        Test(culture + " credit with explicit delivery validates its address", CheckExplicitDeliveryCredit);
        foreach (var supply in new[] { null, "", "  \t\r\n" })
            Test(culture + " heating category omitted for blank supply [" + supply + "]", () => {
                var model = HeatingModel("11.1", "30"); model.CounterPart.SupplyAccountNo = supply;
                CheckHeatingPayloads(model, false);
            });
        Test(culture + " heating category omitted without recipient", () => {
            var model = HeatingModel("11.1", "31"); model.CounterPart = null;
            CheckHeatingPayloads(model, false);
        });
        foreach (var code in new[] { "10", "20", "32" })
            Test(culture + " heating category omitted for other fuel " + code, () =>
                CheckHeatingPayloads(HeatingModel("1.1", code), false));
        foreach (var type in new[] { "1.2", "1.3", "2.1", "11.2" })
        foreach (var code in new[] { "30", "31" })
            Test(culture + " heating category omitted for other type " + type + " / " + code, () =>
                CheckHeatingPayloads(HeatingModel(type, code), false));
        Test(culture + " heating category omitted for valid nonfuel invoice", () => {
            var model = HeatingModel("1.1", null); model.InvoiceHeader.FuelInvoice = false;
            CheckHeatingPayloads(model, false);
        });
        foreach (var code in new[] { "30", "31" })
            Test(culture + " nonfuel flag excludes heating category without weakening validation / " + code, () => {
                var model = HeatingModel("1.1", code); model.InvoiceHeader.FuelInvoice = false;
                var before = JsonConvert.SerializeObject(model);
                Equal<int?>(null, MyDataHeaderFields.SpecialInvoiceCategory(model));
                // A fuel code on a nonfuel invoice is already invalid. Keep that
                // validation rather than sending an invalid invoice to test omission.
                foreach (var provider in new[] { InvoiceProviderCatalog.MyDataKey, InvoiceProviderCatalog.ITimologiaKey, InvoiceProviderCatalog.DirectIlydaKey })
                    Throws<ProviderInvoiceValidationException>(() => Factory.CreatePayloadMapper(provider).Serialize(model, Guid.NewGuid()));
                Equal(before, JsonConvert.SerializeObject(model));
            });
        Test(culture + " heating line need not be the first or only line", () => {
            var model = HeatingModel("1.1", "10");
            var heating = JsonConvert.DeserializeObject<InvoiceDetail>(JsonConvert.SerializeObject(model.InvoiceDetails[0]));
            heating.LineNumber = 2; heating.FuelCode = "31";
            model.InvoiceDetails = new[] { model.InvoiceDetails[0], heating };
            model.InvoiceSummary.TotalNetValue *= 2; model.InvoiceSummary.TotalVATAmount *= 2; model.InvoiceSummary.TotalGrossValue *= 2;
            CheckHeatingPayloads(model, true);
        });
        Test(culture + " heating classification does not leak into a subsequent serialization", () => {
            var model = HeatingModel("11.4", "30"); CheckHeatingPayloads(model, true, false);
            model.CounterPart.SupplyAccountNo = null; CheckHeatingPayloads(model, false);
        });
        Test(culture + " Ilyda normalizes category in custom embedded XML", () => {
            var model = HeatingModel("1.1", "30");
            var before = JsonConvert.SerializeObject(model);
            Func<InvoiceModel, string> oldSerializer = m => {
                var xml = XDocument.Parse(WorkflowInvoiceXml.Build(m));
                xml.Descendants(Ns + "movePurpose").Remove();
                xml.Descendants(Ns + "specialInvoiceCategory").Remove();
                xml.Descendants(Ns + "otherDeliveryNoteHeader").Remove();
                xml.Descendants(Ns + "isDeliveryNote").Remove();
                return xml.ToString(SaveOptions.DisableFormatting);
            };
            var json = JObject.Parse(IlydaInvoiceProvider.PrepareRequestJson(model, oldSerializer));
            CheckHeatingXml(EmbeddedXml(json), true);
            Equal(JTokenType.Integer, json["aadeData"]["aadeSpecialInvoiceCategory"].Type);
            Equal(before, JsonConvert.SerializeObject(model));
            model.CounterPart.SupplyAccountNo = null;
            Func<InvoiceModel, string> staleSerializer = m => {
                var xml = XDocument.Parse(WorkflowInvoiceXml.Build(m));
                xml.Descendants(Ns + "fuelInvoice").Single().AddAfterSelf(new XElement(Ns + "specialInvoiceCategory", 11));
                return xml.ToString(SaveOptions.DisableFormatting);
            };
            json = JObject.Parse(IlydaInvoiceProvider.PrepareRequestJson(model, staleSerializer));
            Check(json["aadeData"] == null, "Ineligible Ilyda payload retained aadeData.");
            CheckHeatingXml(EmbeddedXml(json), false);
        });
    }

    private static InvoiceModel HeatingModel(string type, string code)
    {
        var model = Builder.Build(Invoice());
        model.InvoiceHeader.InvoiceType = type;
        model.InvoiceHeader.FuelInvoice = true;
        // Reproduce invoices saved before heating-allowance documents were
        // transmitted as delivery notes.
        model.InvoiceHeader.MovePurpose = MovePurposeEnum.None;
        model.InvoiceDetails[0].FuelCode = code;
        model.CounterPart.SupplyAccountNo = " 123456789 ";
        if (type == "5.1") model.InvoiceHeader.CorrelatedInvoices = new long[] { 123456 };
        return model;
    }

    private static void CheckHeatingPayloads(InvoiceModel model, bool expected, bool? delivery = null)
    {
        bool expectDelivery = delivery ?? expected;
        var before = JsonConvert.SerializeObject(model);
        Equal<int?>(expected ? (int?)11 : null, MyDataHeaderFields.SpecialInvoiceCategory(model));
        var direct = Factory.CreatePayloadMapper(InvoiceProviderCatalog.MyDataKey).Serialize(model, Guid.NewGuid());
        CheckHeatingXml(direct, expected, expectDelivery);
        if (model.InvoiceHeader.InvoiceType == "5.1")
        {
            var originalMark = XDocument.Parse(direct).Descendants(Ns + "correlatedInvoices").Single().Value;
            Equal("123456", originalMark);
        }
        Equal(before, JsonConvert.SerializeObject(model));

        var itimologia = JObject.Parse(Factory.CreatePayloadMapper(InvoiceProviderCatalog.ITimologiaKey).Serialize(model, Guid.NewGuid()));
        var category = itimologia["invoice_header"]["special_invoice_category"];
        var deliveryNote = itimologia["invoice_header"]["is_delivery_note"];
        var movePurpose = itimologia["invoice_header"]["move_purpose"];
        var deliveryHeader = itimologia["invoice_header"]["other_delivery_note_header"];
        if (expected)
        {
            Equal(JTokenType.String, category.Type); Equal("11", (string)category);
        }
        else Check(category == null, "iTimologia must omit the ineligible category.");
        if (expectDelivery)
        {
            Equal(JTokenType.Boolean, deliveryNote.Type); Equal(true, (bool)deliveryNote);
            Equal(JTokenType.Integer, movePurpose.Type); Equal(1, (int)movePurpose);
            Check(deliveryHeader?["loading_address"]?["city"] != null, "iTimologia loading address is missing.");
            Check(deliveryHeader?["delivery_address"]?["city"] != null, "iTimologia delivery address is missing.");
        }
        else
        {
            Check(deliveryNote == null && movePurpose == null && deliveryHeader == null, "Unexpected iTimologia delivery fields.");
        }
        Equal(before, JsonConvert.SerializeObject(model));

        var ilyda = JObject.Parse(Factory.CreatePayloadMapper(InvoiceProviderCatalog.DirectIlydaKey).Serialize(model, Guid.NewGuid()));
        category = ilyda["aadeData"]?["aadeSpecialInvoiceCategory"];
        if (expected)
        {
            Equal(JTokenType.Integer, category.Type); Equal(11, (int)category);
        }
        else Check(category == null && ilyda["aadeData"] == null, "Ilyda must omit the category and unnecessary aadeData.");
        if (expectDelivery) Check(ilyda["delivery"]?["deliveryAddress"]?["deliveryCity"] != null, "Ilyda delivery address is missing.");
        else Check(ilyda["delivery"] == null, "Unexpected Ilyda delivery address.");
        var embedded = EmbeddedXml(ilyda);
        CheckHeatingXml(embedded, expected, expectDelivery);
        Equal(before, JsonConvert.SerializeObject(model));
    }

    private static string EmbeddedXml(JObject ilyda)
    {
        var attachment = ilyda["additionalSupportDocs"].Single(d => (string)d["description"] == "##InvoicesDoc##");
        return Encoding.UTF8.GetString(Convert.FromBase64String((string)attachment["reference"]));
    }

    private static void CheckHeatingXml(string xml, bool expected, bool? delivery = null)
    {
        MyDataSchema.Validate(xml);
        var header = XDocument.Parse(xml).Descendants(Ns + "invoiceHeader").Single();
        var categories = header.Elements(Ns + "specialInvoiceCategory").ToArray();
        Equal(expected ? 1 : 0, categories.Length);
        if (expected)
        {
            Equal("11", categories[0].Value);
            Equal(Ns + "fuelInvoice", ((XElement)categories[0].PreviousNode).Name);
        }
        var deliveryNotes = header.Elements(Ns + "isDeliveryNote").ToArray();
        bool expectDelivery = delivery ?? expected;
        Equal(expectDelivery ? 1 : 0, deliveryNotes.Length);
        if (expectDelivery)
        {
            Equal("true", deliveryNotes[0].Value);
            Equal("1", header.Elements(Ns + "movePurpose").Single().Value);
            var deliveryHeader = header.Elements(Ns + "otherDeliveryNoteHeader").Single();
            Check(deliveryHeader.Element(Ns + "loadingAddress")?.Element(Ns + "city") != null, "XML loading address is missing.");
            Check(deliveryHeader.Element(Ns + "deliveryAddress")?.Element(Ns + "city") != null, "XML delivery address is missing.");
        }
        else Check(!header.Elements(Ns + "movePurpose").Any() && !header.Elements(Ns + "otherDeliveryNoteHeader").Any(), "Unexpected myDATA delivery fields.");
    }
}
