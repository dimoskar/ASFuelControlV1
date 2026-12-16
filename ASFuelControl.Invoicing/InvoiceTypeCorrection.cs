using System;
using System.Linq;
using System.Xml.Linq;
using Exedron.Invoicing.Core;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ASFuelControl.Invoicing
{
    public sealed class InvoiceMarkCancellationRejectedException : InvalidOperationException
    {
        public InvoiceMarkCancellationRejectedException(string message) : base(message) { }
    }

    public sealed class InvoiceTypeCorrectionPlan
    {
        public Guid OriginalId, CreditId, ReplacementId, OriginalTypeId, CreditTypeId, OriginalAttemptId;
        public string OriginalDescription, CreditSeries, ReplacementSeries;
        public long OriginalMark;
        public bool DirectCancellation;
        public InvoiceWorkflowSnapshot Original;
        public InvoiceBuildRequest ReplacementSource;
        public Newtonsoft.Json.Linq.JObject Host;

        public InvoiceBuildRequest Request(bool credit, int number, string series, DateTime date)
        {
            var source = credit ? Original.Invoice : ReplacementSource ?? Original.Invoice;
            var request = Copy(source);
            if (!credit && request.Delivery != null && request.Delivery.Departure == source.Invoice.PrintedDateTime)
            {
                // The ordinary type 222 mapping takes departure from the document's issue time.
                request.Delivery.Departure = date;
            }
            request.Invoice.InvoiceId = credit ? CreditId : ReplacementId;
            request.Invoice.Number = number;
            request.Invoice.Series = series ?? "";
            request.Invoice.PrintedDateTime = date;
            request.Invoice.InvoiceSeries.Series = series ?? "";
            // A replacement sent after a successful MARK cancellation is a
            // retransmission of the same transaction.  Preserve its payment
            // method; only the reversing credit note is issued on credit.
            request.Invoice.PaymentType = credit
                ? InvoicePaymentType.Credit
                : Original.Invoice.Invoice.PaymentType;
            request.Invoice.InvoiceSeries.InvoiceType.InvoiceTypeMode = credit ? InvoiceMode.Credit : InvoiceMode.Normal;
            request.Invoice.InvoiceSeries.InvoiceType.IsRetail = credit;
            request.Parents = credit
                ? new[] { new InvoiceParent { Invoice = Copy(Original.Invoice.Invoice), Transmission = new TransmissionEvidence { Status = 3, Mark = OriginalMark } } }
                : new InvoiceParent[0];
            request.SaleCorrelations = null;
            request.RequireIssuedIdentity = true;
            return request;
        }

        public static T Copy<T>(T value)
        {
            string json = JsonConvert.SerializeObject(value);
            return JsonConvert.DeserializeObject<T>(json);
        }

        public static InvoiceTypeCorrectionPlan FromJson(string json)
        {
            // Host is an untyped JObject. Keep the saved SQL decimals exact on resume.
            var settings = new JsonSerializerSettings { FloatParseHandling = FloatParseHandling.Decimal, DateParseHandling = DateParseHandling.None };
            return JsonConvert.DeserializeObject<InvoiceTypeCorrectionPlan>(json, settings);
        }
    }

    public static class InvoiceTypeCorrectionPolicy
    {
        public static void RequireCurrentReplacement(InvoiceTypeCorrectionPlan plan, InvoiceBuildRequest current)
        {
            var resolver = new InvoiceTypeResolver();
            var builder = new InvoiceBuilder(resolver);
            var currentModel = builder.Build(current);
            // Older reserved plans used the original sale with the retail flag cleared.
            var planned = plan.ReplacementSource;
            if (planned == null)
            {
                planned = InvoiceTypeCorrectionPlan.Copy(plan.Original.Invoice);
                planned.Invoice.InvoiceSeries.InvoiceType.IsRetail = false;
            }
            var plannedModel = builder.Build(planned);
            RequireMatchingFields(plannedModel, currentModel);
        }

        private static bool ReceiptOmittedRecipientPostalCode(byte[] acceptedMyDataRequest)
        {
            if (acceptedMyDataRequest == null) return false;
            XNamespace ns = "http://www.aade.gr/myDATA/invoice/v1.0";
            using (var stream = new System.IO.MemoryStream(acceptedMyDataRequest, false))
            {
                var document = XDocument.Load(stream);
                if (document.Root?.Name != ns + "InvoicesDoc") return false;
                var invoice = document.Root.Elements(ns + "invoice").SingleOrDefault();
                var header = invoice?.Element(ns + "invoiceHeader");
                if ((string)header?.Element(ns + "invoiceType") != "11.1") return false;
                string postalCode = (string)invoice.Element(ns + "counterpart")?.Element(ns + "address")?.Element(ns + "postalCode");
                return string.IsNullOrWhiteSpace(postalCode);
            }
        }

        private static void ValidateReplacementSource(InvoiceBuildRequest original, InvoiceBuildRequest current, InvoiceBuilder builder, byte[] acceptedMyDataRequest)
        {
            var wholesale = builder.Build(current);
            if (wholesale.InvoiceHeader.InvoiceType != "1.1")
            {
                throw new InvalidOperationException($"Με τις τρέχουσες ρυθμίσεις αναμένεται τύπος 1.1, βρέθηκε {wholesale.InvoiceHeader.InvoiceType}.");
            }
            if (current.Movement != null || current.Parents?.Any() == true || current.SaleCorrelations?.Any() == true)
            {
                throw new InvalidOperationException("Εξαιρείται: διακίνηση βυτιοφόρου ή συσχετισμένο παραστατικό.");
            }

            // Compare the sale under its original classification. The validated wholesale
            // source, including its ordinary delivery settings, stays intact for issuance.
            var comparable = InvoiceTypeCorrectionPlan.Copy(current);
            comparable.Invoice.InvoiceSeries.InvoiceType.IsRetail = true;
            comparable.Invoice.InvoiceSeries.IsDeliveryNote = original.Invoice.InvoiceSeries.IsDeliveryNote;
            comparable.Delivery = original.Delivery;
            var originalModel = builder.Build(original);
            var currentSale = builder.Build(comparable);
            var savedAddress = originalModel.CounterPart?.Address;
            var currentAddress = currentSale.CounterPart?.Address;
            if (savedAddress != null && currentAddress != null && string.IsNullOrWhiteSpace(savedAddress.PostalCode) &&
                !string.IsNullOrWhiteSpace(currentAddress.PostalCode) && ReceiptOmittedRecipientPostalCode(acceptedMyDataRequest))
            {
                // Only align the comparison copy. The credit and replacement keep their respective addresses.
                currentAddress.PostalCode = savedAddress.PostalCode;
            }
            RequireMatchingFields(originalModel, currentSale);
            // The transmitted net value already includes the discount.
            for (int i = 0; i < original.Invoice.InvoiceLines.Count; i++)
            {
                decimal saved = original.Invoice.InvoiceLines[i].DiscountAmount.GetValueOrDefault();
                decimal actual = current.Invoice.InvoiceLines[i].DiscountAmount.GetValueOrDefault();
                if (saved != actual)
                {
                    var savedDiscount = new JValue(saved);
                    var currentDiscount = new JValue(actual);
                    throw Difference($"InvoiceLines[{i}].DiscountAmount", savedDiscount, currentDiscount);
                }
            }
        }

        public static void RequireMatchingFields<T>(T original, T current)
        {
            var settings = new JsonSerializerSettings { FloatParseHandling = FloatParseHandling.Decimal, DateParseHandling = DateParseHandling.None };
            string originalJson = JsonConvert.SerializeObject(original);
            string currentJson = JsonConvert.SerializeObject(current);
            var originalFields = JsonConvert.DeserializeObject<JToken>(originalJson, settings);
            var currentFields = JsonConvert.DeserializeObject<JToken>(currentJson, settings);
            CompareFields(originalFields, currentFields);
        }

        private static void CompareFields(JToken original, JToken current)
        {
            if (original is JObject savedObject && current is JObject currentObject)
            {
                foreach (var field in savedObject.Properties())
                {
                    CompareFields(field.Value, currentObject[field.Name]);
                }
                foreach (var field in currentObject.Properties())
                {
                    if (savedObject.Property(field.Name) == null)
                    {
                        throw Difference(field.Value.Path, null, field.Value);
                    }
                }
                return;
            }
            if (original is JArray savedArray && current is JArray currentArray)
            {
                if (savedArray.Count != currentArray.Count)
                {
                    var savedCount = new JValue(savedArray.Count);
                    var currentCount = new JValue(currentArray.Count);
                    throw Difference(original.Path + ".Count", savedCount, currentCount);
                }
                for (int i = 0; i < savedArray.Count; i++)
                {
                    CompareFields(savedArray[i], currentArray[i]);
                }
                return;
            }
            if (IsNumber(original) && IsNumber(current) && (decimal)original == (decimal)current)
            {
                return;
            }
            if (!JToken.DeepEquals(original, current))
            {
                string path = original?.Path ?? current.Path;
                throw Difference(path, original, current);
            }
        }

        private static bool IsNumber(JToken value)
        {
            return value?.Type == JTokenType.Float || value?.Type == JTokenType.Integer;
        }

        private static InvalidOperationException Difference(string path, JToken original, JToken current)
        {
            string savedValue = original?.ToString(Formatting.None) ?? "(απόν)";
            string currentValue = current?.ToString(Formatting.None) ?? "(απόν)";
            return new InvalidOperationException($"{path} — αρχική τιμή {savedValue}, σημερινή τιμή {currentValue}.");
        }

        public static void Validate(InvoiceTypeCorrectionPlan plan)
        {
            Validate(plan, null);
        }

        public static void Validate(InvoiceTypeCorrectionPlan plan, byte[] acceptedRequest)
        {
            if (plan?.Original?.Invoice?.Invoice == null || plan.Original.Provider == null ||
                plan.OriginalMark <= 0 || plan.OriginalAttemptId == Guid.Empty)
                throw new InvalidOperationException("Απαιτείται αποθηκευμένη και αποδεκτή αρχική διαβίβαση.");
            if (plan.Original.Payment != null ||
                plan.Original.Invoice.Invoice.PaymentType != InvoicePaymentType.Cash &&
                plan.Original.Invoice.Invoice.PaymentType != InvoicePaymentType.Credit)
                throw new InvalidOperationException("Εξαιρείται: πληρωμή POS/IRIS/στόλου.");
            if (plan.Original.Signing != null &&
                plan.Original.Provider.ProviderKey != InvoiceProviderCatalog.MyDataKey)
                throw new InvalidOperationException("Η αποθηκευμένη φορολογική σήμανση δεν ανήκει σε σύνθετη ροή απευθείας myDATA.");
            if (plan.Original.Invoice.Movement != null || plan.Original.Invoice.Delivery != null ||
                plan.Original.Invoice.Invoice.InvoiceSeries.IsDeliveryNote ||
                (plan.Original.Invoice.SaleCorrelations != null && System.Linq.Enumerable.Any(plan.Original.Invoice.SaleCorrelations)) ||
                (plan.Original.Invoice.Parents != null && System.Linq.Enumerable.Any(plan.Original.Invoice.Parents)))
                throw new InvalidOperationException("Εξαιρείται: διακίνηση ή συσχετισμένο παραστατικό.");

            var resolver = new InvoiceTypeResolver();
            var builder = new InvoiceBuilder(resolver);
            var original = builder.Build(plan.Original.Invoice);
            if (original.InvoiceHeader.InvoiceType != "11.1" ||
                plan.Original.Invoice.Invoice.InvoiceSeries.InvoiceType.InvoiceTypeMode != InvoiceMode.Normal)
                throw new InvalidOperationException("Η αποθηκευμένη αρχική έκδοση δεν είναι κανονική απόδειξη 11.1.");

            bool direct = plan.Original.Provider.ProviderKey == InvoiceProviderCatalog.MyDataKey;
            if (direct != plan.DirectCancellation)
                throw new InvalidOperationException("Η μέθοδος διόρθωσης δεν συμφωνεί με την αρχική διαδρομή.");
            if (plan.CreditId == Guid.Empty || plan.CreditTypeId == Guid.Empty)
                throw new InvalidOperationException("Η διόρθωση απαιτεί τύπο πιστωτικού λιανικής 11.4 (και ως εναλλακτική αν απορριφθεί η ακύρωση MARK).");

            if (plan.ReplacementSource != null)
            {
                var acceptedMyDataRequest = direct ? acceptedRequest : null;
                ValidateReplacementSource(plan.Original.Invoice, plan.ReplacementSource, builder, acceptedMyDataRequest);
            }
            var replacementRequest = plan.Request(false, 1, plan.ReplacementSeries, DateTime.Now);
            var replacement = builder.Build(replacementRequest);
            if (replacement.InvoiceHeader.InvoiceType != "1.1")
                throw new InvalidOperationException("Η επανέκδοση δεν επιλύεται ως τιμολόγιο 1.1.");
            var creditRequest = plan.Request(true, 1, plan.CreditSeries, DateTime.Now);
            var credit = builder.Build(creditRequest);
            if (credit.InvoiceHeader.InvoiceType != "11.4")
                throw new InvalidOperationException("Το διορθωτικό δεν επιλύεται ως πιστωτικό λιανικής 11.4.");
        }
    }

    public static class InvoiceTypeCorrectionRunner
    {
        public static void Run(bool directCancellation, Func<long> cancelMark,
            Func<bool, bool, InvoiceWorkflowResult> issue, Action<string, string> save, Func<bool> paused)
        { Run(directCancellation, cancelMark, issue, save, paused, null); }

        public static void Run(bool directCancellation, Func<long> cancelMark,
            Func<bool, bool, InvoiceWorkflowResult> issue, Action<string, string> save, Func<bool> paused,
            Func<InvoiceWorkflowResult, string> finalizeReplacement)
        {
            if (paused()) return;
            bool useCredit = !directCancellation;
            if (directCancellation)
            {
                try
                {
                    long mark = cancelMark();
                    if (mark <= 0) { save("CancellationPending", "Η έκβαση της ακύρωσης MARK δεν επιβεβαιώθηκε."); return; }
                    save("MarkCancelled", "Ακυρώθηκε το αρχικό MARK. Εκκρεμεί η επανέκδοση 1.1.");
                }
                catch (InvoiceMarkCancellationRejectedException ex)
                {
                    useCredit = true;
                    save("CancellationRejected", "Η ΑΑΔΕ απέρριψε την ακύρωση MARK (" + ex.Message +
                        "). Θα χρησιμοποιηθεί πιστωτικό 11.4 πριν από την επανέκδοση 1.1.");
                }
            }
            if (paused()) return;
            if (useCredit)
            {
                var credit = issue(true, directCancellation);
                if (!credit.Accepted) { save("CreditPending", Describe("Πιστωτικό 11.4", credit)); return; }
                save("CreditAccepted", "Το πιστωτικό 11.4 έγινε αποδεκτό. Εκκρεμεί η επανέκδοση 1.1.");
            }
            if (paused()) return;
            var replacement = issue(false, directCancellation && useCredit);
            if (!replacement.Accepted) { save("ReplacementPending", Describe("Επανέκδοση 1.1", replacement)); return; }
            if (finalizeReplacement != null)
            {
                save("ReplacementAccepted", "Η επανέκδοση 1.1 έγινε αποδεκτή. Εκκρεμεί η ενημέρωση του MARK στο myDiesel.");
                if (paused()) return;
                string pending = finalizeReplacement(replacement);
                if (!string.IsNullOrWhiteSpace(pending)) { save("MyDieselPending", pending); return; }
            }
            string completed = directCancellation && !useCredit
                ? "Ολοκληρώθηκε η ακύρωση MARK και η επανέκδοση 1.1."
                : directCancellation
                    ? "Η ακύρωση MARK απορρίφθηκε. Ολοκληρώθηκε η εναλλακτική πίστωση 11.4 και η επανέκδοση 1.1."
                    : "Ολοκληρώθηκε η πίστωση 11.4 και η επανέκδοση 1.1.";
            if (finalizeReplacement != null) completed += " Ενημερώθηκε το MARK στο myDiesel.";
            save("Completed", completed);
        }

        private static string Describe(string stage, InvoiceWorkflowResult result) =>
            stage + ": " + result.FiscalState + ". " + string.Join("; ", result.Response?.Errors ?? new string[0]);
    }
}
