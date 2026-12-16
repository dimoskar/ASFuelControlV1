using System;
using System.Linq;
using System.Text;
using ASFuelControl.Invoicing;
using ASFuelControl.Invoicing.Mapping;
using ASFuelControl.Invoicing.Persistence;
using Exedron.Invoicing.Adapters.Samtec;
using Exedron.Invoicing.Core;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ASFuelControl.Windows.Threads
{
    internal static partial class SharedInvoiceRuntime
    {
        private static InvoiceBuildRequest MapSavedInvoice(Data.Invoice invoice, SharedInvoiceConfiguration config, ProviderRoute route)
        {
            string json = JsonConvert.SerializeObject(config.Mapping);
            var mapping = JsonConvert.DeserializeObject<MappingContext>(json);
            if (mapping == null) throw new InvalidOperationException("Explicit mapping configuration is required.");
            mapping.Company = ReadHostCompany();
            mapping.Environment = route.TestMode ? FiscalEnvironment.Test : FiscalEnvironment.Production;
            var providers = new ProviderSubmissionService(sql.Value, config);
            foreach (var parent in invoice.ParentInvoiceRelations.Where(relation => relation.IsExternalFiscalCorrelation))
            {
                mapping.Parents[parent.ParentInvoiceId] = providers.LoadParentEvidence(parent.ParentInvoiceId);
            }
            var mapper = new HostInvoiceMapper();
            return mapper.Map(invoice, mapping);
        }

        private static Guid RequireSignedMyDataAdmin(Data.DatabaseModel db)
        {
            Guid admin = Data.DatabaseModel.UserLoggedIn;
            if (!db.ApplicationUsers.Any(user => user.ApplicationUserId == admin && user.UserLevel == 0))
                throw new InvalidOperationException("Η διαβίβαση σημασμένου παραστατικού επιτρέπεται μόνο σε διαχειριστή.");
            return admin;
        }

        internal static string SendSignedInvoiceToMyData(Guid id)
        {
            using (var db = new Data.DatabaseModel(Properties.Settings.Default.DBConnection))
            {
                Guid admin = RequireSignedMyDataAdmin(db);
                using (var lease = sql.Value.EnterInvoice(id))
                {
                    var invoice = db.Invoices.SingleOrDefault(i => i.InvoiceId == id);
                    if (invoice == null || invoice.Number <= 0 || invoice.IsCanceled)
                        return "Επιλέξτε αριθμημένο, ενεργό παραστατικό.";
                    var recorded = db.MyDataInvoices.FirstOrDefault(i => i.InvoiceId == id);
                    if (recorded != null)
                        return recorded.Mark > 0 ? "Έχει ήδη διαβιβαστεί με MARK " + recorded.Mark + "." :
                            "Υπάρχει προηγούμενη εγγραφή διαβίβασης. Ελέγξτε την έκβαση στο ιστορικό του παραστατικού.";

                    var store = new SqlInvoiceWorkflowStore(sql.Value);
                    var bytes = store.Load(lease);
                    InvoiceWorkflowSnapshot snapshot = null;
                    if (bytes != null)
                    {
                        string json = Encoding.UTF8.GetString(bytes);
                        snapshot = JsonConvert.DeserializeObject<InvoiceWorkflowSnapshot>(json);
                    }
                    var history = new SqlFiscalHistoryStore(sql.Value);
                    var last = history.Load(lease, FiscalJournalFamily.Submission).LastOrDefault();
                    var signed = history.Load(lease, FiscalJournalFamily.Signing).LastOrDefault();
                    string signature = invoice.InvoiceSignature;
                    string qr = invoice.QRCodeData;
                    if (snapshot?.Signing != null || signed != null)
                    {
                        if (signed == null || signed.State != "Signed" || signed.AttemptId != snapshot?.Signing?.AttemptId ||
                            !signed.RequestPayload.SequenceEqual(snapshot.Signing.Payload))
                            return "Απαιτείται επιβεβαιωμένη φορολογική σήμανση για το επιλεγμένο παραστατικό.";
                        var evidence = JObject.Parse(signed.SnapshotJson);
                        signature = (string)evidence["Signature"];
                        qr = (string)evidence["QrCode"] ?? qr;
                    }
                    else if (snapshot != null && snapshot.SignedMyData == null)
                        return "Η αποθηκευμένη ροή δεν περιέχει σήμανση φορολογικού μηχανισμού.";
                    if (!SamtecFiscalSigner.ValidSignature(signature))
                        return "Το παραστατικό δεν έχει φορολογική υπογραφή.";
                    if (snapshot?.SignedMyData != null && snapshot.SignedMyData.Signature != signature)
                        return "Η υπογραφή διαφέρει από την εγκεκριμένη διαβίβαση. Ελέγξτε το ιστορικό του παραστατικού.";
                    if (snapshot?.Provider != null && snapshot.Provider.ProviderKey != InvoiceProviderCatalog.MyDataKey ||
                        snapshot?.Payment != null || snapshot?.MyDieselCouponCaseId != null ||
                        history.Load(lease, FiscalJournalFamily.Cancellation).Count != 0 ||
                        history.Load(lease, FiscalJournalFamily.ProviderSession).Count != 0 || history.Load(lease, FiscalJournalFamily.Payment).Count != 0)
                        return "Υπάρχει άλλη φορολογική ροή. Ελέγξτε το ιστορικό του παραστατικού.";
                    if (last != null && (snapshot?.Provider?.ProviderKey != InvoiceProviderCatalog.MyDataKey ||
                        !last.Scope.StartsWith(InvoiceProviderCatalog.MyDataKey + "|", StringComparison.Ordinal)))
                        return "Η προηγούμενη διαβίβαση απαιτεί ανάκτηση στον αρχικό προορισμό.";

                    var providers = new ProviderSubmissionService(sql.Value, new CurrentCredentials());
                    if (last?.State == "Accepted")
                    {
                        var accepted = ProviderSubmissionService.ReadAcceptedResponse(last);
                        return RecordSignedMyDataMark(id, accepted);
                    }
                    if (last != null && (last.State != "Rejected" && last.State != "RetryAuthorized" || ProviderSubmissionService.IsLegacyMyDataError228(last)))
                        return RecoverSignedMyData(id, providers);

                    if (snapshot?.SignedMyData == null && last == null)
                    {
                        var approval = new SignedMyDataApproval { AdministratorId = admin, Signature = signature, FiscalQr = qr };
                        PrepareSignedMyData(db, invoice, lease, store, bytes, snapshot, approval);
                    }
                    if (last?.State == "Rejected" && snapshot.SignedMyData != null)
                    {
                        CorrectRejectedSignedMyData(invoice, lease, store, bytes, snapshot);
                    }
                    var result = workflow.Value.Process(id, null, false, retryRejected: last != null);
                    if (result.Accepted) return "Διαβιβάστηκε στο myDATA. MARK " + result.Response.Mark;
                    string errors = string.Join("\r\n", result.Response?.Errors ?? new string[0]);
                    var attempt = history.Load(lease, FiscalJournalFamily.Submission).LastOrDefault();
                    if (attempt != null && attempt.State != "Rejected")
                    {
                        return RecoverSignedMyData(id, providers);
                    }
                    return errors + "\r\nΕλέγξτε τα στοιχεία και επαναλάβετε από τον κατάλογο.";
                }
            }
        }

        private static void PrepareSignedMyData(Data.DatabaseModel db, Data.Invoice invoice, IFiscalDocumentLease lease,
            SqlInvoiceWorkflowStore store, byte[] bytes, InvoiceWorkflowSnapshot snapshot, SignedMyDataApproval approval)
        {
            EnsureProcessingDependenciesCompleted(invoice);
            if (snapshot == null && new SqlFiscalOwnershipStore(sql.Value).Owns(lease) ||
                new SqlMyDieselStore(sql.Value).FindBlockingByInvoice(invoice.InvoiceId) != null)
                throw new InvalidOperationException("Υπάρχει εκκρεμής ειδική ροή. Ελέγξτε το ιστορικό του παραστατικού.");
            var config = SharedInvoicingSettings.LoadRuntime();
            var route = snapshot?.Provider ?? config.DirectMyData;
            if (route == null && config.Version == 1) route = config.Route(invoice).Provider;
            if (route?.ProviderKey != InvoiceProviderCatalog.MyDataKey || config.Version != 1 && route.TestMode != config.TestMode)
                throw new InvalidOperationException("Ελέγξτε τις ρυθμίσεις απευθείας myDATA και το περιβάλλον της εγκατάστασης.");
            if (snapshot == null)
            {
                var printer = InvoiceTypeCorrectionPlan.Copy(config.DefaultPrinter ?? new SharedPrinterProfile());
                printer.Thermal = invoice.InvoiceType.IsLaserPrint != true;
                if (printer.Thermal) printer.PrinterName = SharedInvoiceConfiguration.PrinterName(invoice);
                var content = PrintAgent.RenderSharedInvoiceContent(db, invoice);
                snapshot = new InvoiceWorkflowSnapshot { InvoiceId = invoice.InvoiceId, PrintFormat = SharedInvoicePrinting.Format,
                    PrintContent = Encoding.UTF8.GetBytes(content), PrintDestination = JsonConvert.SerializeObject(printer),
                    CompanyQrContent = Reports.BrandData.SetBrandData(invoice) };
            }
            snapshot.Provider = route;
            if (snapshot.Invoice == null) snapshot.Invoice = MapSavedInvoice(invoice, config, route);
            snapshot.SignedMyData = approval;
            InvoiceWorkflowService.ValidateSignedMyData(snapshot, invoice.InvoiceId);
            string json = JsonConvert.SerializeObject(snapshot);
            byte[] updated = Encoding.UTF8.GetBytes(json);
            store.AttachSignedMyData(lease, bytes, updated, approval.Signature);
        }

        private static void CorrectRejectedSignedMyData(Data.Invoice invoice, IFiscalDocumentLease lease,
            SqlInvoiceWorkflowStore store, byte[] bytes, InvoiceWorkflowSnapshot snapshot)
        {
            var config = SharedInvoicingSettings.LoadRuntime();
            var current = MapSavedInvoice(invoice, config, snapshot.Provider);
            var corrected = InvoiceWorkflowService.MergeSignedInvoiceForSubmission(snapshot.Invoice, current);
            var resolver = new InvoiceTypeResolver();
            var builder = new InvoiceBuilder(resolver);
            var originalModel = builder.Build(snapshot.Invoice);
            var correctedModel = builder.Build(corrected);
            var decision = InvoiceWorkflowService.AssessContinuation(snapshot.Provider, originalModel, correctedModel,
                invoice.InvoiceId, "Rejected", true, out var comparison);
            if (decision.Action != InvoiceContinuationAction.Resend && decision.Action != InvoiceContinuationAction.ContinueExisting)
            {
                string differences = string.Join(", ", comparison.ChangedPaths ?? new string[0]);
                throw new InvalidOperationException(decision.Reason + " " + differences);
            }
            snapshot.Invoice = corrected;
            InvoiceWorkflowService.ValidateSignedMyData(snapshot, invoice.InvoiceId);
            string json = JsonConvert.SerializeObject(snapshot);
            byte[] updated = Encoding.UTF8.GetBytes(json);
            store.ReplaceAfterRejectedSubmission(lease, bytes, updated);
        }

        private static string RecoverSignedMyData(Guid id, ProviderSubmissionService providers)
        {
            var recovered = providers.Recover(id);
            if (recovered.Accepted) return RecordSignedMyDataMark(id, recovered.Response);
            string details = string.Join("\r\n", recovered.Response?.Errors ?? new string[0]);
            return recovered.State + "\r\n" + details + "\r\nΕπιλέξτε ξανά τη διαβίβαση από τον κατάλογο για συνέχιση.";
        }

        private static string RecordSignedMyDataMark(Guid id, Exedron.Invoicing.Core.Models.InvoiceResponse response)
        {
            long mark;
            if (!long.TryParse(response.Mark, out mark) || mark <= 0) throw new InvalidOperationException("Δεν επιβεβαιώθηκε MARK.");
            ProjectAcceptedSubmissionEvidence(id, response, mark);
            return "Το myDATA έχει αποδεχθεί το παραστατικό. MARK " + mark;
        }
    }
}
