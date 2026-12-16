using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using ASFuelControl.Invoicing;
using ASFuelControl.Invoicing.Mapping;
using ASFuelControl.Invoicing.Persistence;
using Exedron.Invoicing.Core;
using Exedron.Invoicing.Core.Models;
using Exedron.Invoicing.Adapters;
using Exedron.Invoicing.Adapters.Samtec;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ASFuelControl.Windows.Threads
{
    internal sealed class SharedInvoiceStatus
    {
        internal InvoiceWorkflowSnapshot Snapshot;
        internal FiscalAttemptEvidence[] Attempts;
        internal FiscalAttemptEvidence[] Revisions;
        internal bool HistoryTruncated;
        internal string PendingSummary;
        internal bool CanSubmitPrinted;
        internal bool CanReplaceLegacyFiscalEvidence;
        internal bool CanPrintHistorical;
        internal bool AlreadyPrinted;
        internal FiscalAttemptEvidence UnconfirmedSamtecAttempt;
        internal ProviderRoute ConfiguredProvider;
        internal string ConnectionProblem;
        internal string InvoiceSignature;
        internal Guid? RetryPaymentAttemptId;
        internal Guid? PaymentAttemptId;
        internal Guid? OriginalPaymentAttemptId;
        internal Guid? RefundOriginalInvoiceId;
        internal PaymentCompensationRecord Compensation;
        internal bool CanVoidPayment;
        internal bool CanRecoverVoid;
        internal bool CanRefundPayment;
        internal bool CanRecoverRefund;
        internal bool IsRefundPayment;
        internal ProviderResendAssessment ProviderResend;
        internal bool LegacyDuplicateNeedsRecovery;
        internal bool CanChangePaymentMethod;
        internal Guid? PaymentChangeAttemptId;
        internal bool AutomaticPaymentRecoveryPaused;
        internal bool VoidedPaymentRequiresPaymentMethodChange;
        internal bool IssueDateMismatchRejected;
        internal bool CanReissueAfterIssueDateMismatch;
        internal bool IssueDateReissuePrepared;
        internal Guid? IssueDateRejectedSubmissionId;
        internal ProviderRoute IssueDateReissueProvider;
        internal Guid? CancelledMyDieselCouponCaseId;
        internal decimal? IssueDateReissueTotal;
        internal string IssueDateReissueBlockReason;
        internal int PaymentType;
        internal string State(string family) => Attempts.LastOrDefault(a => a.Family == family)?.State ?? "Δεν ξεκίνησε";
    }
    internal static partial class SharedInvoiceRuntime
    {
        internal const int RecentHistoryLimitPerAttempt = 100;

        internal static SharedInvoiceStatus ReadStatus(Guid id)
        {
            return ReadStatus(id, false);
        }

        internal static SharedInvoiceStatus ReadStatusWithHistory(Guid id)
        {
            return ReadStatus(id, true);
        }

        private static SharedInvoiceStatus ReadStatus(Guid id,
            bool includeRecentHistory)
        {
            SharedInvoiceStatus status;
            using (var lease = sql.Value.EnterInvoice(id))
            {
                var bytes = new SqlInvoiceWorkflowStore(sql.Value).Load(lease);
                var history = new SqlFiscalHistoryStore(sql.Value);
                var entries = Enum.GetValues(typeof(FiscalJournalFamily)).Cast<FiscalJournalFamily>().SelectMany(f => history.Load(lease,f)).OrderBy(a => a.CreatedUtc).ToArray();
                FiscalAttemptEvidence[] revisions = new FiscalAttemptEvidence[0];
                bool historyTruncated = false;
                if (includeRecentHistory)
                {
                    var recent = new System.Collections.Generic.List<FiscalAttemptEvidence>();
                    foreach (FiscalAttemptEvidence entry in entries)
                    {
                        object parsedFamily = Enum.Parse(
                            typeof(FiscalJournalFamily), entry.Family);
                        var family = (FiscalJournalFamily)parsedFamily;
                        IReadOnlyList<FiscalAttemptEvidence> attemptHistory =
                            history.LoadRecentHistorySummary(lease, family,
                                entry.AttemptId,
                                RecentHistoryLimitPerAttempt);
                        recent.AddRange(attemptHistory);
                        if (entry.Revision >= RecentHistoryLimitPerAttempt)
                        {
                            historyTruncated = true;
                        }
                    }

                    revisions = recent.OrderBy(item => item.UpdatedUtc).ToArray();
                }

                string snapshotJson = bytes == null
                    ? null
                    : Encoding.UTF8.GetString(bytes);
                InvoiceWorkflowSnapshot snapshot = snapshotJson == null
                    ? null
                    : JsonConvert.DeserializeObject<InvoiceWorkflowSnapshot>(
                        snapshotJson);
                status = new SharedInvoiceStatus
                {
                    Snapshot = snapshot,
                    Attempts = entries,
                    Revisions = revisions,
                    HistoryTruncated = historyTruncated
                };
                status.InvoiceSignature = ReadInvoiceSignature(entries);
                var paymentEntry = entries.LastOrDefault(a => a.Family == "Payment" && a.Operation == "Payment");
                status.AutomaticPaymentRecoveryPaused = snapshot?.Payment != null && SqlProviderPaymentStore.RequiresManualRecovery(sql.Value, lease, paymentEntry);
                InvoicePaymentMethodChange latestPaymentMethodChange =
                    status.Snapshot?.PaymentMethodChanges?.LastOrDefault();
                bool paymentWasSuperseded = paymentEntry != null &&
                    latestPaymentMethodChange != null &&
                    latestPaymentMethodChange.Supersedes(paymentEntry.AttemptId, paymentEntry.UpdatedUtc) &&
                    (paymentEntry.State == "Declined" ||
                     paymentEntry.State == "Failed" ||
                     paymentEntry.State == "Voided" || paymentEntry.State == ProviderPaymentAttemptStates.Superseded);
                status.VoidedPaymentRequiresPaymentMethodChange =
                    paymentEntry?.State == "Voided" &&
                    !paymentWasSuperseded;
                if (status.Snapshot?.Payment != null && paymentEntry?.PayloadFormat == "provider-payment.v2.json" &&
                    !paymentWasSuperseded)
                {
                    var paymentRequest = JsonConvert.DeserializeObject<ProviderPaymentAttemptRequest>(Encoding.UTF8.GetString(paymentEntry.RequestPayload));
                    var effectiveRoute = Newtonsoft.Json.Linq.JObject.Parse(paymentRequest.WorkflowContext)["Route"].ToObject<PaymentRoute>();
                    status.Snapshot.Payment = effectiveRoute; status.Snapshot.Provider = effectiveRoute.Provider;
                    status.RetryPaymentAttemptId = new ProviderPaymentService(sql.Value,new CurrentCredentials()).GetRetryablePaymentAttemptId(id);
                }
                if (status.Snapshot?.Provider != null && entries.Length == 0)
                {
                    try { status.ConfiguredProvider = CurrentConnection(status.Snapshot.Provider); }
                    catch (Exception ex) { status.ConnectionProblem = ex.Message; }
                }
                // Reading status previews the current connection without rewriting
                // the workflow or starting any external action.
                using (var db = new Data.DatabaseModel(Properties.Settings.Default.DBConnection))
                {
                    var invoice = db.Invoices.SingleOrDefault(i => i.InvoiceId == id);
                    status.AlreadyPrinted = invoice?.IsPrinted == true;
                    var signingAttempt = entries.LastOrDefault();
                    if (snapshot?.Signing?.Scope.SignerKey == SamtecFiscalSigner.Key && snapshot.Payment == null &&
                        signingAttempt?.Operation == "Sign" && signingAttempt.State == "Unknown" &&
                        entries.All(entry => entry.Family == "Signing" && entry.State != "Signed") &&
                        invoice != null && !status.AlreadyPrinted && string.IsNullOrWhiteSpace(invoice.InvoiceSignature) &&
                        string.IsNullOrWhiteSpace(invoice.QRCodeData) && !db.MyDataInvoices.Any(item => item.InvoiceId == id && item.Mark > 0))
                    {
                        var originalScope = JsonConvert.DeserializeObject<FiscalSigningScope>(signingAttempt.Scope);
                        if (FiscalSigningCoordinator.SameScope(snapshot.Signing.Scope, originalScope))
                        {
                            status.UnconfirmedSamtecAttempt = signingAttempt;
                        }
                    }
                    status.CanPrintHistorical = status.Snapshot == null && entries.Length == 0 &&
                        invoice?.IsPrinted == true && invoice.Number > 0;
                    status.PaymentType = invoice?.PaymentType ??
                        (int)Common.Enumerators.PaymentTypeEnum.Cash;
                    SharedInvoiceRoute currentRoute = null;
                    if (entries.Length > 0 && invoice != null)
                    {
                        try
                        {
                            currentRoute = settings.Value.Route(invoice);
                            status.ConfiguredProvider = currentRoute.Provider;
                        }
                        catch
                        {
                            status.ConfiguredProvider = null;
                        }
                    }
                    status.CanChangePaymentMethod = PaymentMethodCanChange(lease,db,invoice,status,entries);
                    AssessIssueDateMismatchReissue(db, invoice, status, entries, currentRoute);
                    if (status.Snapshot == null && entries.Length == 0)
                    {
                        bool hasLegacy = db.MyDataInvoices.Any(i => i.InvoiceId == id);
                        status.PendingSummary = settings.Value.PendingInvoiceSummary(invoice,hasLegacy);
                        status.CanSubmitPrinted = settings.Value.CanSubmitPrintedInvoice(invoice,hasLegacy);
                        status.CanReplaceLegacyFiscalEvidence = settings.Value
                            .CanReplaceLegacyFiscalEvidence(invoice, hasLegacy);
                    }
                }
            }
            ReadPaymentCompensationStatus(id,status);
            FiscalAttemptEvidence latestSubmission = status.Attempts
                .LastOrDefault(attempt => attempt.Family == "Submission");
            status.LegacyDuplicateNeedsRecovery = ProviderSubmissionService.IsLegacyITimologiaExternalIdConflict(latestSubmission) ||
                ProviderSubmissionService.IsLegacyMyDataError228(latestSubmission);
            if (status.Snapshot?.Provider != null && status.Attempts.Any(a => a.Family == "Submission"))
            {
                try
                {
                    status.ProviderResend = status.LegacyDuplicateNeedsRecovery
                        ? null
                        : new ProviderSubmissionService(sql.Value,
                            new CurrentCredentials()).GetResendAssessment(id);
                }
                catch { status.ProviderResend = null; }
            }
            return status;
        }
        private static void AssessIssueDateMismatchReissue(Data.DatabaseModel db,
            Data.Invoice invoice, SharedInvoiceStatus status, FiscalAttemptEvidence[] entries,
            SharedInvoiceRoute currentRoute)
        {
            var snapshot = status?.Snapshot;
            var savedInvoice = snapshot?.Invoice?.Invoice;
            var submission = entries.LastOrDefault(entry => entry.Family == "Submission");
            status.IssueDateMismatchRejected = ProviderSubmissionService.IsIssueDateMismatchRejection(submission);
            if (!status.IssueDateMismatchRejected) return;
            status.IssueDateRejectedSubmissionId = submission.AttemptId;
            Action<string> block = reason => status.IssueDateReissueBlockReason = reason;
            if (invoice == null || savedInvoice == null || snapshot?.Provider == null || snapshot.LocalOnly)
            { block("Δεν υπάρχει πλήρης αποθηκευμένη ροή παρόχου για ασφαλή επανέκδοση."); return; }
            bool signedDirectMyData = IsSignedDirectMyDataReissue(snapshot,
                entries);
            if ((snapshot.Signing != null || entries.Any(entry =>
                    entry.Family == "Signing")) && !signedDirectMyData)
            { block("Υπάρχει ιστορικό σήμανσης που δεν μπορεί να αντικατασταθεί με ασφάλεια."); return; }
            if (snapshot.Payment != null || entries.Any(entry => entry.Family == "Payment" || entry.Family == "ProviderSession"))
            { block("Υπάρχει συναλλαγή POS/IRIS ή υπογραφή πληρωμής. Πρέπει πρώτα να συμφωνηθεί η ακύρωση ή επανασύνδεσή της με τη νέα φορολογική ταυτότητα."); return; }
            if (invoice.Number <= 0)
            { block("Το παραστατικό δεν έχει αποθηκευμένο αρχικό αριθμό."); return; }
            if (!string.IsNullOrWhiteSpace(invoice.InvoiceSignature) ||
                !string.IsNullOrWhiteSpace(invoice.QRCodeData))
            { block("Το παραστατικό έχει ήδη αποθηκευμένη σήμανση ή QR."); return; }
            if (db.MyDataInvoices.Any(value => value.InvoiceId == invoice.InvoiceId && value.Mark > 0))
            { block("Το παραστατικό έχει ήδη MARK."); return; }
            var other = SqlInvoiceWorkflowStore.FindIssueDateReissueBlocker(invoice.InvoiceId, entries, signedDirectMyData);
            if (other?.State == "RetryAuthorized")
            { block("Η προηγούμενη έγκριση επανάληψης δεν αντιστοιχεί σε απορριφθείσα διαβίβαση με την ίδια ταυτότητα παρόχου. Ελέγξτε την αρχική διαβίβαση στον πάροχο."); return; }
            if (other != null)
            { block("Υπάρχει πρόσθετο φορολογικό ιστορικό: " + other.Family + " / " + other.State + "."); return; }
            bool originalIdentity = invoice.Number == savedInvoice.Number &&
                string.Equals(invoice.Series ?? string.Empty,savedInvoice.Series ?? string.Empty,
                    StringComparison.Ordinal) && invoice.TransactionDate == savedInvoice.PrintedDateTime;
            // The host row can have an allocated replacement even if the process
            // stopped before freezing the new request.
            bool pendingReplacement = invoice.Number > savedInvoice.Number &&
                string.Equals(invoice.Series ?? string.Empty,savedInvoice.Series ?? string.Empty,
                    StringComparison.Ordinal) && invoice.TransactionDate.Date <= DateTime.Today;
            var couponStore = new SqlMyDieselStore(sql.Value);
            var blockingCoupon = couponStore.FindBlockingByInvoice(invoice.InvoiceId);
            if (blockingCoupon != null || entries.Any(entry => entry.Family == "MyDiesel"))
            { block("Η υπόθεση myDiesel χρειάζεται επιβεβαίωση ακύρωσης πριν από την επανέκδοση."); return; }

            var previousReissue = snapshot.IssueDateReissues?.LastOrDefault();
            bool previouslyPrepared = previousReissue?.RejectedSubmissionAttemptId == submission.AttemptId &&
                previousReissue.Number == savedInvoice.Number && previousReissue.IssueDate == savedInvoice.PrintedDateTime &&
                !snapshot.MyDieselCouponCaseId.HasValue;
            if (originalIdentity && previouslyPrepared && invoice.TransactionDate.Date == DateTime.Today)
            {
                status.IssueDateReissueProvider = snapshot.Provider;
                status.IssueDateReissuePrepared = true;
                status.CanReissueAfterIssueDateMismatch = true;
                return;
            }
            if (!originalIdentity && !pendingReplacement)
            { block("Ο αποθηκευμένος αριθμός, η σειρά ή η ημερομηνία έχουν ήδη αλλάξει. Απαιτείται έλεγχος πριν από νέα αρίθμηση."); return; }
            if (originalIdentity && invoice.TransactionDate.Date >= DateTime.Today)
            { block("Η αποθηκευμένη ημερομηνία δεν είναι παλαιότερη από τη σημερινή."); return; }

            var destination = currentRoute?.Provider;
            if (currentRoute == null || currentRoute.LocalOnly || destination == null ||
                !ProviderSubmissionService.HasSameIssuerAndEnvironment(snapshot.Provider, destination) ||
                (signedDirectMyData ? !SameReissueDestination(snapshot.Provider, destination) : currentRoute.Signing != null))
            { block("Η νέα διαβίβαση απαιτεί ρυθμισμένο πάροχο για τον ίδιο εκδότη, υποκατάστημα και περιβάλλον. Η υπογεγραμμένη διαβίβαση απαιτεί την αρχική διαδρομή."); return; }

            if (snapshot.MyDieselCouponCaseId.HasValue)
            {
                var couponCaseId = snapshot.MyDieselCouponCaseId.Value;
                using (var couponLease = couponStore.Acquire(couponCaseId))
                {
                    var coupon = ReadCancelledReissueCoupon(couponStore, couponLease, snapshot);
                    if (coupon == null)
                    { block("Η ακύρωση του κουπονιού myDiesel δεν έχει επιβεβαιωθεί στο ιστορικό της υπόθεσης."); return; }

                    var total = PendingMyDieselSelectionStore.PreviewCancelledExciseDiscount(invoice,
                        savedInvoice, coupon, pendingReplacement);
                    if (!total.HasValue)
                    { block("Το ποσό της έκπτωσης myDiesel δεν συμφωνεί με τις αποθηκευμένες αξίες. Απαιτείται έλεγχος της έκπτωσης."); return; }
                    status.CancelledMyDieselCouponCaseId = couponCaseId;
                    status.IssueDateReissueTotal = total;
                }
            }
            status.IssueDateReissueProvider = destination;
            status.CanReissueAfterIssueDateMismatch = true;
        }

        private static bool SameReissueDestination(ProviderRoute left, ProviderRoute right)
        {
            var leftJson = JsonConvert.SerializeObject(left);
            var rightJson = JsonConvert.SerializeObject(right);
            return string.Equals(leftJson, rightJson, StringComparison.Ordinal);
        }

        private static MyDieselCouponCaseRecord ReadCancelledReissueCoupon(SqlMyDieselStore store,
            IFiscalDocumentLease lease, InvoiceWorkflowSnapshot snapshot)
        {
            var coupon = store.Load(lease);
            var scope = snapshot.MyDieselScope;
            if (coupon == null || coupon.InvoiceId != snapshot.InvoiceId ||
                coupon.CouponCaseId != snapshot.MyDieselCouponCaseId || scope == null ||
                coupon.Environment != scope.Environment || coupon.CompanyVat != scope.CompanyVat ||
                coupon.ReservedBranchNum != scope.BranchNum || coupon.CredentialProfileId != scope.CredentialProfileId ||
                coupon.ReservedStationAmdika != scope.StationAmdika ||
                coupon.ExciseDiscountPerLitre != snapshot.MyDieselExciseDiscountPerLitre)
                return null;

            var attempts = store.LoadAttempts(lease);
            return MyDieselCouponService.CanReissueWithoutCancelledCoupon(coupon, attempts) ? coupon : null;
        }

        private static bool IsSignedDirectMyDataReissue(
            InvoiceWorkflowSnapshot snapshot, FiscalAttemptEvidence[] entries)
        {
            if (snapshot?.Provider == null || snapshot.Signing == null ||
                entries == null || snapshot.Provider.ProviderKey !=
                    InvoiceProviderCatalog.MyDataKey)
            {
                return false;
            }

            FiscalAttemptEvidence latestSigning = entries.LastOrDefault(entry =>
                entry.Family == "Signing");
            return latestSigning?.State == "Signed";
        }
        internal static string ChangePaymentMethod(Guid id, int expectedPaymentType, int paymentType, Guid? confirmedAttemptId)
        {
            if (!Enum.IsDefined(typeof(Common.Enumerators.PaymentTypeEnum),paymentType))
                throw new ArgumentOutOfRangeException(nameof(paymentType));
            using (var lease = sql.Value.EnterInvoice(id))
            {
                int previous;
                using (var db = new Data.DatabaseModel(Properties.Settings.Default.DBConnection))
                {
                    var invoice = db.Invoices.SingleOrDefault(value => value.InvoiceId == id);
                    if (invoice == null) throw new InvalidOperationException("Το παραστατικό δεν βρέθηκε.");
                    previous = invoice.PaymentType ?? (int)Common.Enumerators.PaymentTypeEnum.Cash;
                }
                if (previous == paymentType) return "Ο τρόπος πληρωμής δεν άλλαξε.";
                var current = ReadStatus(id);
                if (previous != expectedPaymentType || !current.CanChangePaymentMethod || current.PaymentChangeAttemptId != confirmedAttemptId)
                    throw new InvalidOperationException("Η κατάσταση της συναλλαγής άλλαξε. Ανανεώστε το παραστατικό.");

                string operatorName = string.IsNullOrWhiteSpace(Program.CurrentUserName) ? Environment.UserName : Program.CurrentUserName;
                var store = new SqlInvoiceWorkflowStore(sql.Value);
                var originalBytes = store.Load(lease);
                byte[] replacementBytes = null;
                if (originalBytes != null)
                {
                    var saved = JsonConvert.DeserializeObject<InvoiceWorkflowSnapshot>(
                        Encoding.UTF8.GetString(originalBytes));
                    var replacement = new Source(false,false,null,paymentType).Prepare(lease);
                    RequireSamePaymentChangeScope(saved,replacement);

                    // The provider account and selected printer remain frozen. POS
                    // routing is regenerated only when the new method requires it.
                    replacement.Provider = saved.Provider;
                    if (replacement.Payment != null)
                    {
                        var provider = saved.Provider ?? throw new InvalidOperationException(
                            "Η νέα πληρωμή POS απαιτεί τον αποθηκευμένο πάροχο του παραστατικού.");
                        replacement.Payment = new PaymentRoute(provider,replacement.Payment.Endpoint,
                            replacement.Payment.TerminalId,replacement.Payment.ITimologiaSignatureFormat,
                            replacement.Payment.IlydaProtocol,replacement.Payment.PosMode);
                    }
                    replacement.PrintDestination = saved.PrintDestination;
                    replacement.PrintFormat = saved.PrintFormat;
                    replacement.Version = Math.Max(saved.Version,replacement.Version);
                    replacement.PaymentMethodChanges = saved.PaymentMethodChanges == null
                        ? new System.Collections.Generic.List<InvoicePaymentMethodChange>()
                        : new System.Collections.Generic.List<InvoicePaymentMethodChange>(saved.PaymentMethodChanges);
                    replacement.PaymentMethodChanges.Add(new InvoicePaymentMethodChange {
                        PreviousPaymentType = previous, PaymentType = paymentType,
                        ChangedBy = operatorName, ChangedUtc = DateTime.UtcNow,
                        PaymentChangeAttemptId = confirmedAttemptId
                    });
                    string json = JsonConvert.SerializeObject(replacement);
                    replacementBytes = Encoding.UTF8.GetBytes(json);
                }
                store.ChangePaymentMethod(lease,originalBytes,replacementBytes,previous,paymentType,confirmedAttemptId,operatorName);
                return "Ο τρόπος πληρωμής ενημερώθηκε. Η έκδοση του παραστατικού θα συνεχιστεί με τον νέο τρόπο πληρωμής.";
            }
        }
        private static void RequireSamePaymentChangeScope(InvoiceWorkflowSnapshot saved,
            InvoiceWorkflowSnapshot replacement)
        {
            if (saved == null || replacement == null || saved.InvoiceId != replacement.InvoiceId ||
                saved.LocalOnly != replacement.LocalOnly ||
                !SameProviderIdentity(saved.Provider,replacement.Provider) ||
                (saved.Signing == null) != (replacement.Signing == null) ||
                saved.Signing != null && !FiscalSigningCoordinator.SameIssuerScope(
                    saved.Signing.Scope,replacement.Signing.Scope) ||
                saved.MyDieselCouponCaseId != replacement.MyDieselCouponCaseId ||
                JsonConvert.SerializeObject(saved.MyDieselScope) !=
                    JsonConvert.SerializeObject(replacement.MyDieselScope))
                throw new InvalidOperationException(
                    "Η αλλαγή πληρωμής πρέπει να διατηρεί διαδρομή, εκδότη και δεσμευμένο myDiesel του παραστατικού.");
        }
        private static bool SameProviderIdentity(ProviderRoute left, ProviderRoute right)
        {
            if (left == null || right == null) return left == null && right == null;
            return left.ProviderKey == right.ProviderKey && left.TestMode == right.TestMode &&
                left.IssuerVat == right.IssuerVat && left.IssuerBranch == right.IssuerBranch;
        }
        private static bool PaymentMethodCanChange(IFiscalDocumentLease lease, Data.DatabaseModel db, Data.Invoice invoice,
            SharedInvoiceStatus status, FiscalAttemptEvidence[] entries)
        {
            if (invoice == null || invoice.Number <= 0 || invoice.IsPrinted == true ||
                !string.IsNullOrWhiteSpace(invoice.InvoiceSignature) ||
                !string.IsNullOrWhiteSpace(invoice.QRCodeData) ||
                db.MyDataInvoices.Any(value => value.InvoiceId == invoice.InvoiceId && value.Mark > 0))
                return false;
            if (!Enum.IsDefined(typeof(Common.Enumerators.PaymentTypeEnum),status.PaymentType))
                return false;
            if (status.Snapshot == null) return entries.Length == 0;
            var payment = entries.LastOrDefault(entry => entry.Family == "Payment");
            if (payment != null && payment.Operation == "Payment" &&
                payment.State != "Voided" && payment.State != ProviderPaymentAttemptStates.Superseded)
            {
                bool fiscalBlocker = entries.Any(entry => entry.Family != "Payment" && entry.Family != "ProviderSession" && !AllowsPaymentChange(entry));
                if (fiscalBlocker) return false;
                var workflows = new SqlInvoiceWorkflowStore(sql.Value);
                Guid? candidate = workflows.PaymentChangeCandidate(lease);
                status.PaymentChangeAttemptId = candidate;
                return candidate.HasValue;
            }
            return entries.All(AllowsPaymentChange);
        }

        private static bool AllowsPaymentChange(FiscalAttemptEvidence entry)
        {
            return entry.Family == "Signing" && entry.Operation == "Sign" &&
                    (entry.State == "Prepared" || entry.State == "Rejected" || entry.State == "FailedBeforeDispatch") ||
                entry.Family == "Submission" && entry.Operation == "Issue" && entry.State == "Rejected" ||
                entry.Family == "ProviderSession" && entry.Operation == "SignPayment" &&
                    (entry.State == "Rejected" || entry.State == "Cancelled" || entry.State == "Expired" || entry.State == ProviderPaymentAttemptStates.Superseded) ||
                entry.Family == "Payment" &&
                    (entry.Operation == "Payment" &&
                        (entry.State == "Declined" ||
                         entry.State == "Failed" ||
                         entry.State == "Voided" || entry.State == ProviderPaymentAttemptStates.Superseded) ||
                     entry.Operation == "Void" &&
                        entry.State == FiscalPaymentState.Accepted.ToString());
        }
        private static void ReadPaymentCompensationStatus(Guid id, SharedInvoiceStatus status)
        {
            var payment = status.Attempts.LastOrDefault(a => a.Family == "Payment" && a.Operation == "Payment");
            status.PaymentAttemptId = payment?.AttemptId;
            status.OriginalPaymentAttemptId = payment?.OriginalAttemptId;
            PaymentCompensationRecord local;
            using (var lease = sql.Value.EnterInvoice(id)) local = new SqlPaymentCompensationStore(sql.Value).Load(lease);
            if (local?.Operation == "Void")
            {
                status.Compensation = local;
                status.CanRecoverVoid = local.State == FiscalPaymentState.Processing || local.State == FiscalPaymentState.Unknown;
            }
            bool issuanceUncertain = status.Attempts.Any(a => a.Family == "Submission" && a.State != "Rejected") ||
                status.Attempts.Any(a => a.Family == "Cancellation" || a.Family == "Print");
            status.CanVoidPayment = payment?.State == "Approved" && !issuanceUncertain &&
                (local == null || local.Operation == "Void" && local.State == FiscalPaymentState.Prepared);

            Guid[] parents;
            using (var db = new Data.DatabaseModel(Properties.Settings.Default.DBConnection))
            {
                int processingDependencyType =
                    (int)Common.Enumerators.InvoiceRelationTypeEnum.ProcessingDependency;
                parents = db.InvoiceRelations.Where(relation =>
                        relation.ChildInvoiceId == id &&
                        relation.RelationType != processingDependencyType)
                    .Select(relation => relation.ParentInvoiceId)
                    .Distinct()
                    .ToArray();
            }
            if (parents.Length != 1) return;
            status.RefundOriginalInvoiceId = parents[0];
            PaymentCompensationRecord parentOperation;
            FiscalAttemptEvidence[] originalPayments, originalSubmissions, originalCancellations;
            using (var parentLease = sql.Value.EnterInvoice(parents[0]))
            {
                var history = new SqlFiscalHistoryStore(sql.Value);
                parentOperation = new SqlPaymentCompensationStore(sql.Value).Load(parentLease);
                originalPayments = history.Load(parentLease,FiscalJournalFamily.Payment).ToArray();
                originalSubmissions = history.Load(parentLease,FiscalJournalFamily.Submission).ToArray();
                originalCancellations = history.Load(parentLease,FiscalJournalFamily.Cancellation).ToArray();
            }
            bool sameRefund = parentOperation?.Operation == "Refund" && RefundCredit(parentOperation) == id;
            if (sameRefund)
            {
                status.Compensation = parentOperation;
                status.IsRefundPayment = true;
                status.CanRecoverRefund = (parentOperation.State == FiscalPaymentState.Processing || parentOperation.State == FiscalPaymentState.Unknown) &&
                    payment != null && (payment.State == "Pending" || payment.State == "Unknown" || payment.State == "Mismatch");
            }
            var originalPayment = originalPayments.LastOrDefault(a => a.Operation == "Payment");
            bool originalEligible = originalPayment?.State == "Invoiced" && originalSubmissions.LastOrDefault()?.State == "Accepted" &&
                originalCancellations.Length == 0;
            bool creditComplete = status.State("Submission") == "Accepted" && status.Attempts.Any(a => a.Family == "Print" &&
                (a.State == "HandedOff" || a.State == "Confirmed"));
            status.CanRefundPayment = originalEligible && !creditComplete &&
                (parentOperation == null && !status.Attempts.Any(a => a.Family == "Payment") || sameRefund && !status.CanRecoverRefund);
            if (payment?.PayloadFormat == "provider-payment.v2.json")
            {
                try
                {
                    var request = JsonConvert.DeserializeObject<ProviderPaymentAttemptRequest>(Encoding.UTF8.GetString(payment.RequestPayload));
                    status.IsRefundPayment = request.Operation == ProviderPaymentOperation.Refund;
                }
                catch { }
            }
        }
        private static Guid? RefundCredit(PaymentCompensationRecord record)
        {
            try { return (Guid?)JObject.Parse(record.RequestJson)["CreditInvoiceId"]; }
            catch { return null; }
        }
        private static string ReadInvoiceSignature(FiscalAttemptEvidence[] entries)
        {
            var signed = entries.LastOrDefault(a => a.Family == FiscalJournalFamily.Signing.ToString() && a.State == "Signed");
            if (signed != null)
            {
                var value = (string)JObject.Parse(signed.SnapshotJson)["Signature"];
                if (!string.IsNullOrWhiteSpace(value)) return value;
            }
            var accepted = entries.LastOrDefault(a => a.Family == FiscalJournalFamily.Submission.ToString() && a.State == "Accepted");
            if (accepted == null) return null;
            try { return ProviderSubmissionService.ReadAcceptedResponse(accepted).InvoiceSignature; }
            catch { return null; }
        }
        private static string CurrentPrintDestination(Guid id, string selectedPrinter = null)
        {
            // Reprints preserve the original rendered document, but routing is
            // recalculated from the invoice type actually stored in the database.
            var current = SharedInvoicingSettings.LoadRuntime();
            using (var db = new Data.DatabaseModel(Properties.Settings.Default.DBConnection))
            {
                var invoice = db.Invoices.SingleOrDefault(i => i.InvoiceId == id);
                if (invoice == null) throw new InvalidOperationException("Το παραστατικό δεν βρέθηκε.");
                var route = current.Route(invoice);
                if (!string.IsNullOrWhiteSpace(selectedPrinter))
                    route.Printer.PrinterName = selectedPrinter.Trim();
                var printer = SharedInvoicePrinting.ResolveProfile(route.Printer,current.DefaultPrinter);
                return JsonConvert.SerializeObject(printer);
            }
        }
        internal static string CurrentPrinterName(Guid id)
        {
            return JsonConvert.DeserializeObject<SharedPrinterProfile>(CurrentPrintDestination(id)).PrinterName;
        }
        private static FiscalSigningService SigningService() => new FiscalSigningService(sql.Value,scope =>
            new SamtecFiscalSigner((settings.Value.Devices ?? new SamtecDeviceProfile[0]).Single(p => FiscalSigningCoordinator.SameScope(p.Scope,scope))));

        private static bool ApplyStaleDirectPumpDispatchDate(Data.Invoice invoice,
            InvoiceWorkflowSnapshot snapshot, DateTime currentDispatch)
        {
            if (invoice == null || snapshot?.Provider == null || snapshot.LocalOnly ||
                snapshot.Invoice?.Delivery == null ||
                invoice.Number <= 0 || invoice.IsPrinted == true ||
                !HostInvoiceMapper.IsInvoiceWithDelivery(invoice.InvoiceType) ||
                !invoice.InvoiceLines.Any(line => line.SaleTransactionId.HasValue &&
                    line.SaleTransactionId.Value != Guid.Empty))
                return false;

            var previous = snapshot.Invoice.Delivery.Departure;
            if (previous == default(DateTime) || previous.Date >= currentDispatch.Date)
                return false;
            if (currentDispatch.Kind == DateTimeKind.Utc)
                throw new InvalidOperationException(
                    "Η ημερομηνία διακίνησης πρέπει να είναι τοπική φορολογική ώρα.");

            snapshot.Invoice.Delivery.Departure = currentDispatch;
            snapshot.DispatchDateChanges = snapshot.DispatchDateChanges == null
                ? new System.Collections.Generic.List<InvoiceDispatchDateChange>()
                : new System.Collections.Generic.List<InvoiceDispatchDateChange>(
                    snapshot.DispatchDateChanges);
            snapshot.DispatchDateChanges.Add(new InvoiceDispatchDateChange {
                PreviousDispatchDate = previous,
                DispatchDate = currentDispatch,
                ChangedBy = Program.CurrentUserName ?? Environment.UserName,
                ChangedUtc = DateTime.UtcNow
            });
            return true;
        }

        private static bool HasStaleDirectPumpDispatchCandidate(Guid id)
        {
            using (var db = new Data.DatabaseModel(Properties.Settings.Default.DBConnection))
            {
                var invoice = db.Invoices.SingleOrDefault(value => value.InvoiceId == id);
                return invoice != null && invoice.Number > 0 && invoice.IsPrinted != true &&
                    invoice.TransactionDate.Date < DateTime.Today &&
                    HostInvoiceMapper.IsInvoiceWithDelivery(invoice.InvoiceType) &&
                    invoice.InvoiceLines.Any(line => line.SaleTransactionId.HasValue &&
                        line.SaleTransactionId.Value != Guid.Empty);
            }
        }

        private static bool RecoverStaleDirectPumpDispatchDate(Guid id,
            IFiscalDocumentLease lease, SharedInvoiceStatus status)
        {
            if (status?.Snapshot == null ||
                status.Attempts.Any(attempt => attempt.Family == "ProviderSession" ||
                    attempt.Family == "Payment" || attempt.Family == "MyDiesel") ||
                status.Attempts.Any(attempt => attempt.Family == "Submission" &&
                    attempt.State != "Rejected"))
                return false;
            var signing = status.Attempts.LastOrDefault(attempt => attempt.Family == "Signing");
            if (signing != null && signing.State != "Signed" && signing.State != "Rejected" &&
                signing.State != "FailedBeforeDispatch")
                return false;

            var store = new SqlInvoiceWorkflowStore(sql.Value);
            var original = store.Load(lease);
            if (original == null) return false;
            var snapshot = JsonConvert.DeserializeObject<InvoiceWorkflowSnapshot>(
                Encoding.UTF8.GetString(original));
            using (var db = new Data.DatabaseModel(Properties.Settings.Default.DBConnection))
            {
                var invoice = db.Invoices.SingleOrDefault(value => value.InvoiceId == id);
                if (invoice == null || db.MyDataInvoices.Any(value =>
                    value.InvoiceId == id && value.Mark > 0) ||
                    !ApplyStaleDirectPumpDispatchDate(invoice,snapshot,DateTime.Now))
                    return false;
            }

            // Validate the changed provider payload before replacing the durable
            // snapshot. The issued identity and printable document remain frozen.
            var model = new InvoiceBuilder(new InvoiceTypeResolver()).Build(snapshot.Invoice);
            new InvoiceAdapterFactory(new InvoiceTypeResolver())
                .CreatePayloadMapper(snapshot.Provider.ProviderKey).Serialize(model,id);
            var replacement = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(snapshot));
            store.ReplaceDeliveryDispatchForRecovery(lease,original,replacement);
            status.Snapshot = snapshot;
            return true;
        }

        internal static string RecoverStatus(Guid id)
        {
            using (var lease = sql.Value.EnterInvoice(id))
            {
                var status = ReadStatus(id);
                if (status.Snapshot == null) throw new InvalidOperationException("Το παραστατικό δεν έχει αποθηκευμένη κοινή ροή προς ανάκτηση. Ελέγξτε τη σύνοψη.");
                if (status.Snapshot.SignedMyData != null && status.Attempts.Any(a => a.Family == "Submission"))
                {
                    var providers = new ProviderSubmissionService(sql.Value, new CurrentCredentials());
                    return RecoverSignedMyData(id, providers);
                }
                if (status.Attempts.Any(a => a.Family == "Print" && a.Operation != "PrintTF2")) return "Η εκτύπωση έχει δικό της ιστορικό. Χρησιμοποιήστε έλεγχο έκβασης ή επανεκτύπωση.";
                void ContinueRecoveredInvoice(ProviderSubmissionResult submission)
                {
                    if (submission?.Accepted == true && status.Snapshot.Provider?.ProviderKey == InvoiceProviderCatalog.ITimologiaKey &&
                        (status.LegacyDuplicateNeedsRecovery || status.State("Submission") == "ReconciliationRequired"))
                    {
                        // Project the durable acceptance and let the existing print workflow continue.
                        workflow.Value.Process(id, null, false);
                    }
                }
                if (status.Snapshot.Payment != null && status.Attempts.Any(a => a.Family == "Payment" || a.Family == "ProviderSession"))
                {
                    var payment = new ProviderPaymentService(sql.Value,new CurrentCredentials()).Recover(id);
                    ContinueRecoveredInvoice(payment.Submission);
                    return "Πληρωμή: " + payment.Payment?.State + " / Διαβίβαση: " + payment.Submission?.State +
                        (string.IsNullOrWhiteSpace(payment.Payment?.ErrorMessage) ? "" : "\r\n" + payment.Payment.ErrorMessage);
                }
                if (status.Attempts.Any(a => a.Family == "Submission"))
                {
                    var result = new ProviderSubmissionService(sql.Value,new CurrentCredentials()).Recover(id);
                    ContinueRecoveredInvoice(result);
                    return result.State + "\r\n" + string.Join("\r\n", result.Response?.Errors ?? new string[0]) + "\r\n" + string.Join("\r\n", result.Response?.Warnings ?? new string[0]);
                }
                if (status.Attempts.Any(a => a.Family == "Signing"))
                    return SigningService().Recover(new FiscalDocumentReference(FiscalDocumentKind.Invoice,id)).State.ToString();
                return "Δεν υπάρχει εξωτερική προσπάθεια προς ανάκτηση.";
            }
        }
        internal static string ConfirmSamtecUnsigned(Guid id, Guid attemptId, long revision, string reference)
        {
            using (var lease = sql.Value.EnterInvoice(id))
            {
                var current = ReadStatus(id);
                var attempt = current.UnconfirmedSamtecAttempt;
                if (attempt == null || attempt.AttemptId != attemptId || attempt.Revision != revision)
                {
                    throw new InvalidOperationException("Η κατάσταση του παραστατικού άλλαξε. Ελέγξτε ξανά τη σήμανση.");
                }
                var document = new FiscalDocumentReference(FiscalDocumentKind.Invoice, id);
                var service = SigningService();
                string operatorName = string.IsNullOrWhiteSpace(Program.CurrentUserName) ? Environment.UserName : Program.CurrentUserName;
                var result = service.ConfirmSamtecUnsigned(document, attemptId, revision, operatorName, reference);
                return result.State.ToString();
            }
        }

        internal static InvoiceWorkflowResult ResumeIssuance(Guid id, Guid? confirmedAttempt = null,
            long? confirmedRevision = null, string confirmedPayloadHash = null, decimal? reviewedFuelQuantity = null)
        {
            if (new SqlHeatingCorrectionStore(sql.Value).IsChild(id,true))
                throw new InvalidOperationException("Η επανέκδοση συνεχίζεται μόνο από την παρτίδα διόρθωσης επιδόματος θέρμανσης.");
            if (new SqlInvoiceTypeCorrectionStore(sql.Value).IsChild(id,true))
                throw new InvalidOperationException("Η επανέκδοση συνεχίζεται μόνο από την παρτίδα διόρθωσης τύπου myDATA.");
            using (var lease = sql.Value.EnterInvoice(id))
            {
                var status = ReadStatus(id);
                if (status.Snapshot == null) throw new InvalidOperationException("Απαιτείται αποθηκευμένη κοινή ροή.");
                if (confirmedAttempt.HasValue)
                {
                    var signing = status.Attempts.LastOrDefault(a => a.Family == "Signing");
                    if (signing?.AttemptId != confirmedAttempt || signing.Revision != confirmedRevision ||
                        (!reviewedFuelQuantity.HasValue && !InvoiceWorkflowService.IsConfirmedUnsignedSamtec(signing)) || status.Snapshot.Signing?.PayloadSha256 != confirmedPayloadHash)
                    {
                        throw new InvalidOperationException("Η προσπάθεια ή το αποθηκευμένο αίτημα άλλαξε. Ανανεώστε το παραστατικό.");
                    }
                }
                if (status.Attempts.Any(a => a.Family == "Print" || a.Family == "Cancellation")) throw new InvalidOperationException("Η έκδοση έχει ήδη ολοκληρωθεί ή ακυρωθεί. Ελέγξτε το ιστορικό.");
                if (reviewedFuelQuantity.HasValue && confirmedAttempt.HasValue && confirmedRevision.HasValue)
                {
                    return workflow.Value.ProcessReviewedFuelQuantity(id, confirmedAttempt.Value, confirmedRevision.Value, confirmedPayloadHash, reviewedFuelQuantity.Value);
                }
                if (status.State("Signing") == "Prepared")
                {
                    if (status.Attempts.Any(a => a.Family != "Signing")) throw new InvalidOperationException("Υπάρχει άλλη εξωτερική προσπάθεια. Απαιτείται έλεγχος.");
                    SigningService().ResumePrepared(new FiscalDocumentReference(FiscalDocumentKind.Invoice,id));
                    status = ReadStatus(id);
                }
                if (!confirmedAttempt.HasValue) RecoverStaleDirectPumpDispatchDate(id,lease,status);
                bool retryableSigning = status.State("Signing") == "Rejected" ||
                    status.State("Signing") == "FailedBeforeDispatch";
                bool retryableSubmission = status.State("Submission") == "Rejected" ||
                    status.State("Submission") == "RetryAuthorized";
                // A definitive device rejection may be corrected from the current
                // invoice calculation. Source.Prepare recalculates and remaps the
                // full workflow before a new Samtec request is persisted.
                IInvoiceWorkflowSource correctionSource = retryableSigning ||
                    retryableSubmission ? new Source(false) : null;
                return workflow.Value.Process(id,correctionSource,false,retryRejected: retryableSigning ||
                    retryableSubmission,
                    retryDeclinedPayment: status.State("Payment") == "Declined" || status.State("Payment") == "Failed");
            }
        }
        internal static InvoiceWorkflowResult ReissueAfterIssueDateMismatch(Guid id, SharedInvoiceStatus confirmed)
        {
            using (var lease = sql.Value.EnterInvoice(id))
            {
                var status = ReadStatus(id);
                if (status?.CanReissueAfterIssueDateMismatch != true ||
                    status.IssueDateRejectedSubmissionId != confirmed.IssueDateRejectedSubmissionId ||
                    status.CancelledMyDieselCouponCaseId != confirmed.CancelledMyDieselCouponCaseId ||
                    status.IssueDateReissueTotal != confirmed.IssueDateReissueTotal ||
                    !SameReissueDestination(status.IssueDateReissueProvider, confirmed.IssueDateReissueProvider) ||
                    status.IssueDateReissuePrepared != confirmed.IssueDateReissuePrepared)
                    throw new InvalidOperationException(
                        "Το παραστατικό δεν είναι πλέον διαθέσιμο για επανέκδοση λόγω ημερομηνίας. Ανανεώστε τη σύνοψη και ελέγξτε το ιστορικό.");
                var saved = status.Snapshot;
                bool supersedeSignedRequest = IsSignedDirectMyDataReissue(
                    saved, status.Attempts);
                var replacement = status.IssueDateReissuePrepared ? saved : PrepareIssueDateReissue(lease, status, supersedeSignedRequest);
                var prepared = new PreparedWorkflowSource(replacement);
                return workflow.Value.ProcessIssueDateReissue(id, prepared, supersedeSignedRequest);
            }
        }

        private static InvoiceWorkflowSnapshot PrepareIssueDateReissue(IFiscalDocumentLease lease,
            SharedInvoiceStatus status, bool supersedeSignedRequest)
        {
            var saved = status.Snapshot;
            var savedInvoice = saved.Invoice.Invoice;
            var id = saved.InvoiceId;
            var couponStore = new SqlMyDieselStore(sql.Value);
            var store = new SqlInvoiceWorkflowStore(sql.Value);
            var cancelledCouponId = status.CancelledMyDieselCouponCaseId;
            using (var couponLease = cancelledCouponId.HasValue ? couponStore.Acquire(cancelledCouponId.Value) : null)
            {
                var previousNumber = savedInvoice.Number;
                var previousSeries = savedInvoice.Series ?? string.Empty;
                var previousIssueDate = savedInvoice.PrintedDateTime;
                var currentIssueDate = new System.Data.SqlTypes.SqlDateTime(DateTime.Now).Value;
                int number;
                string series;
                DateTime issueDate;
                using (var db = new Data.DatabaseModel(Properties.Settings.Default.DBConnection))
                {
                    var invoice = db.Invoices.Single(value => value.InvoiceId == id);
                    bool originalIdentity = invoice.Number == previousNumber &&
                        string.Equals(invoice.Series ?? string.Empty,previousSeries,StringComparison.Ordinal) &&
                        invoice.TransactionDate == previousIssueDate;
                    if (couponLease != null)
                    {
                        var coupon = ReadCancelledReissueCoupon(couponStore, couponLease, saved);
                        var verifiedTotal = coupon == null ? null : PendingMyDieselSelectionStore.PreviewCancelledExciseDiscount(
                            invoice, savedInvoice, coupon, !originalIdentity);
                        if (verifiedTotal != status.IssueDateReissueTotal)
                            throw new InvalidOperationException("Τα επιβεβαιωμένα στοιχεία του κουπονιού myDiesel άλλαξαν.");
                    }
                    if (originalIdentity || invoice.TransactionDate.Date < currentIssueDate.Date)
                    {
                        int allocatedFrom = invoice.Number;
                        var allocatedFromDate = invoice.TransactionDate;
                        number = store.AllocateIssueDateReissueIdentity(
                            lease, allocatedFrom, previousSeries, allocatedFromDate, currentIssueDate);
                        series = previousSeries;
                        issueDate = currentIssueDate;
                    }
                    else
                    {
                        // Recovery after a process stop between atomic counter
                        // allocation and workflow regeneration.
                        number = invoice.Number;
                        series = invoice.Series ?? string.Empty;
                        issueDate = invoice.TransactionDate;
                    }
                    if (couponLease != null && invoice.TotalAmount != status.IssueDateReissueTotal)
                        PendingMyDieselSelectionStore.ClearExciseDiscount(id);
                }

                var previousPreparation = saved.IssueDateReissues?.LastOrDefault();
                bool previousWasNeverSubmitted = previousPreparation?.RejectedSubmissionAttemptId == status.IssueDateRejectedSubmissionId;
                var source = new Source(false, preserveSavedAmounts: cancelledCouponId.HasValue || previousWasNeverSubmitted);
                var replacement = source.Prepare(lease);
                if (replacement?.Provider == null || replacement.LocalOnly ||
                    replacement.Payment != null ||
                    replacement.MyDieselCouponCaseId.HasValue)
                    throw new InvalidOperationException(
                        "Η νέα έκδοση δεν διατηρεί ασφαλή διαδρομή παρόχου χωρίς POS ή myDiesel.");
                bool matchingReplacementSigning = supersedeSignedRequest &&
                    replacement.Signing != null &&
                    FiscalSigningCoordinator.SameScope(saved.Signing.Scope,
                        replacement.Signing.Scope);
                if (supersedeSignedRequest != matchingReplacementSigning ||
                    !supersedeSignedRequest && replacement.Signing != null)
                    throw new InvalidOperationException(
                        "Η νέα έκδοση δεν διατηρεί την ίδια ασφαλή συσκευή σήμανσης.");
                if (!SameReissueDestination(status.IssueDateReissueProvider, replacement.Provider))
                    throw new InvalidOperationException(
                        "Η διαδρομή διαβίβασης άλλαξε μετά την επιβεβαίωση. Ανανεώστε τη σύνοψη πριν συνεχίσετε.");
                var replacementInvoice = replacement.Invoice?.Invoice;
                if (replacementInvoice == null || replacementInvoice.Number != number ||
                    !string.Equals(replacementInvoice.Series ?? string.Empty,series,StringComparison.Ordinal) ||
                    replacementInvoice.PrintedDateTime != issueDate)
                    throw new InvalidOperationException(
                        "Η νέα φορολογική ταυτότητα δεν συμφωνεί με τον αριθμό και την ημερομηνία που αποθηκεύτηκαν.");
                if (cancelledCouponId.HasValue && (replacementInvoice.TotalAmount != status.IssueDateReissueTotal ||
                    replacementInvoice.DiscountAmount != 0))
                    throw new InvalidOperationException("Το νέο ποσό δεν συμφωνεί με την επιβεβαιωμένη αφαίρεση της έκπτωσης myDiesel.");

                // Keep the saved printer and freeze the provider confirmed by the operator.
                replacement.PrintDestination = saved.PrintDestination;
                replacement.PrintFormat = saved.PrintFormat;
                replacement.Version = Math.Max(saved.Version,replacement.Version);
                replacement.PaymentMethodChanges = saved.PaymentMethodChanges;
                replacement.DispatchDateChanges = saved.DispatchDateChanges;
                replacement.MyDieselDetachments = saved.MyDieselDetachments;
                replacement.SubmissionReceiverChanges = saved.SubmissionReceiverChanges;
                replacement.IssueDateReissues = saved.IssueDateReissues == null
                    ? new System.Collections.Generic.List<InvoiceIssueDateReissue>()
                    : new System.Collections.Generic.List<InvoiceIssueDateReissue>(saved.IssueDateReissues);
                var oldModel = new InvoiceBuilder(new InvoiceTypeResolver()).Build(saved.Invoice);
                var newModel = new InvoiceBuilder(new InvoiceTypeResolver()).Build(replacement.Invoice);
                if (!string.Equals(oldModel.InvoiceHeader.InvoiceType,newModel.InvoiceHeader.InvoiceType,
                    StringComparison.Ordinal))
                    throw new InvalidOperationException("Η επανέκδοση δεν επιτρέπεται να αλλάξει τύπο myDATA.");
                var change = new InvoiceIssueDateReissue {
                    RejectedSubmissionAttemptId = status.IssueDateRejectedSubmissionId,
                    PreviousProvider = saved.Provider,
                    Provider = replacement.Provider,
                    CancelledMyDieselCouponCaseId = cancelledCouponId,
                    RemovedMyDieselDiscount = status.IssueDateReissueTotal - savedInvoice.TotalAmount,
                    PreviousNumber = previousNumber, PreviousSeries = previousSeries,
                    PreviousIssueDate = previousIssueDate, Number = number, Series = series,
                    IssueDate = issueDate, InvoiceType = oldModel.InvoiceHeader.InvoiceType,
                    ChangedBy = Program.CurrentUserName ?? Environment.UserName,
                    ChangedUtc = DateTime.UtcNow,
                    Reason = "Ο πάροχος απέρριψε την αρχική ημερομηνία έκδοσης ως μη τρέχουσα."
                };
                if (previousWasNeverSubmitted)
                {
                    change.PreviousProvider = previousPreparation.PreviousProvider ?? saved.Provider;
                    change.PreviousNumber = previousPreparation.PreviousNumber;
                    change.PreviousSeries = previousPreparation.PreviousSeries;
                    change.PreviousIssueDate = previousPreparation.PreviousIssueDate;
                    change.CancelledMyDieselCouponCaseId = previousPreparation.CancelledMyDieselCouponCaseId;
                    change.RemovedMyDieselDiscount = previousPreparation.RemovedMyDieselDiscount;
                }
                replacement.IssueDateReissues.Add(change);
                var original = store.Load(lease);
                var replacementBytes = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(replacement));
                store.ReplaceAfterIssueDateReissue(lease, original,
                    replacementBytes, supersedeSignedRequest);
                return replacement;
            }
        }
        internal static InvoiceWorkflowResult AuthorizeAndResumeSubmission(Guid id)
        {
            SharedInvoiceStatus status = ReadStatus(id);
            FiscalAttemptEvidence previous = status.Attempts.LastOrDefault(
                attempt => attempt.Family == "Submission");
            if (status.Snapshot == null || previous == null ||
                status.ProviderResend?.CanResend != true)
            {
                throw new InvalidOperationException(
                    "Η προηγούμενη διαβίβαση δεν είναι πλέον διαθέσιμη για επανάληψη.");
            }

            InvoiceWorkflowSnapshot regenerated;
            if (status.Snapshot.SignedMyData != null)
            {
                using (var lease = sql.Value.EnterInvoice(id))
                using (var db = new Data.DatabaseModel(Properties.Settings.Default.DBConnection))
                {
                    RequireSignedMyDataAdmin(db);
                    var history = new SqlFiscalHistoryStore(sql.Value);
                    var latest = history.Load(lease, FiscalJournalFamily.Submission).LastOrDefault();
                    if (latest?.AttemptId != previous.AttemptId || latest.Revision != previous.Revision)
                        throw new InvalidOperationException("Η προσπάθεια άλλαξε. Ανανεώστε το ιστορικό διαβίβασης.");
                    var service = new ProviderSubmissionService(sql.Value, new CurrentCredentials());
                    service.AuthorizeResend(id, Program.CurrentUserName, "Επιβεβαιωμένη επανάληψη του αποθηκευμένου σημασμένου παραστατικού στο myDATA.");
                    return workflow.Value.Process(id, null, false, retryRejected: true);
                }
            }
            using (var lease = sql.Value.EnterInvoice(id))
            {
                var currentSource = new Source(false);
                regenerated = currentSource.Prepare(lease);
            }
            var resolver = new InvoiceTypeResolver();
            var builder = new InvoiceBuilder(resolver);
            InvoiceModel previousModel = builder.Build(status.Snapshot.Invoice);
            InvoiceModel currentModel = builder.Build(regenerated.Invoice);
            InvoicePayloadComparison comparison;
            InvoiceContinuationDecision decision = InvoiceWorkflowService
                .AssessContinuation(status.Snapshot.Provider, previousModel,
                    currentModel, id, previous.State, true,
                    out comparison);
            bool reuseFrozenDispatchPayload =
                CanReuseFrozenDirectMyDataDispatchPayload(status.Snapshot,
                    regenerated, previous, comparison);
            if (decision.Action != InvoiceContinuationAction.Resend &&
                decision.Action !=
                    InvoiceContinuationAction.ContinueExisting &&
                reuseFrozenDispatchPayload)
            {
                regenerated = status.Snapshot;
                InvoicePayloadComparison frozenComparison;
                decision = InvoiceWorkflowService.AssessContinuation(
                    status.Snapshot.Provider, previousModel, previousModel,
                    id, previous.State, true, out frozenComparison);
                comparison = frozenComparison;
            }
            if (decision.Action != InvoiceContinuationAction.Resend &&
                decision.Action !=
                    InvoiceContinuationAction.ContinueExisting)
            {
                string changedPaths = comparison.ChangedPaths == null ||
                    comparison.ChangedPaths.Length == 0
                        ? string.Empty
                        : "\r\nΔιαφορές: " + string.Join(", ",
                            comparison.ChangedPaths);
                throw new InvalidOperationException(
                    "Τα τρέχοντα στοιχεία δεν επιτρέπεται να σταλούν πάνω στην εκκρεμή προσπάθεια. " +
                    decision.Reason + changedPaths +
                    "\r\nΑνακτήστε πρώτα την προηγούμενη έκβαση. Αν έχει εκδοθεί, ακυρώστε το MARK για απευθείας myDATA ή επιλέξτε τύπο ακυρωτικού για τον πάροχο και κατόπιν εκδώστε το νέο παραστατικό.");
            }

            var providers = new ProviderSubmissionService(sql.Value,new CurrentCredentials());
            providers.AuthorizeResend(id,Program.CurrentUserName,
                "Ο χειριστής επιβεβαίωσε νέα διαβίβαση μετά από μη επιβεβαιωμένη έκβαση παρόχου.");
            var preparedSource = new PreparedWorkflowSource(regenerated);
            return workflow.Value.Process(id,preparedSource,false,retryRejected:true);
        }

        private static bool CanReuseFrozenDirectMyDataDispatchPayload(
            InvoiceWorkflowSnapshot saved, InvoiceWorkflowSnapshot regenerated,
            FiscalAttemptEvidence previous,
            InvoicePayloadComparison comparison)
        {
            if (saved?.Provider == null || regenerated?.Provider == null ||
                previous == null || comparison == null ||
                saved.Provider.ProviderKey != InvoiceProviderCatalog.MyDataKey ||
                regenerated.Provider.ProviderKey !=
                    InvoiceProviderCatalog.MyDataKey ||
                comparison.Kind != InvoicePayloadComparisonKind.Changed)
            {
                return false;
            }

            bool unresolved = previous.State == "Unknown" ||
                previous.State == "Sending" ||
                previous.State == "RetryAuthorized";
            if (!unresolved)
            {
                return false;
            }

            string savedProviderJson = JsonConvert.SerializeObject(
                saved.Provider);
            string regeneratedProviderJson = JsonConvert.SerializeObject(
                regenerated.Provider);
            bool sameProvider = string.Equals(savedProviderJson,
                regeneratedProviderJson, StringComparison.Ordinal);
            if (!sameProvider)
            {
                return false;
            }

            string[] changedPaths = comparison.ChangedPaths ??
                new string[0];
            if (changedPaths.Length == 0)
            {
                return false;
            }

            const string dispatchDatePath =
                "$.invoice.invoiceHeader.dispatchDate";
            const string dispatchTimePath =
                "$.invoice.invoiceHeader.dispatchTime";
            return changedPaths.All(path =>
                string.Equals(path, dispatchDatePath,
                    StringComparison.OrdinalIgnoreCase) ||
                string.Equals(path, dispatchTimePath,
                    StringComparison.OrdinalIgnoreCase));
        }

        private sealed class PreparedWorkflowSource : IInvoiceWorkflowSource
        {
            private readonly InvoiceWorkflowSnapshot snapshot;

            internal PreparedWorkflowSource(InvoiceWorkflowSnapshot value)
            {
                snapshot = value ?? throw new ArgumentNullException(
                    nameof(value));
            }

            public InvoiceWorkflowSnapshot Prepare(IFiscalDocumentLease lease)
            {
                if (lease == null || lease.Document.DocumentId !=
                    snapshot.InvoiceId)
                {
                    throw new InvalidOperationException(
                        "The prepared invoice workflow does not match the document lease.");
                }
                return snapshot;
            }
        }
        internal static ProviderPaymentResult RetryPayment(Guid id, Guid expectedAttemptId)
        {
            return new ProviderPaymentService(sql.Value,new CurrentCredentials()).RetryPayment(id,expectedAttemptId);
        }
        internal static PaymentCompensationRecord VoidPayment(Guid id, string reason)
        {
            return new ProviderPaymentService(sql.Value,new CurrentCredentials()).VoidAcceptedPayment(id,Program.CurrentUserName + ": " + reason);
        }
        internal static PaymentCompensationRecord RecoverVoid(Guid id)
        {
            return new ProviderPaymentService(sql.Value,new CurrentCredentials()).RecoverVoid(id);
        }
        internal static ProviderPaymentResult RefundPayment(Guid creditInvoiceId, Guid originalInvoiceId)
        {
            var route = ReadOriginalPaymentRoute(originalInvoiceId);
            InvoiceWorkflowSnapshot snapshot;
            using (var lease = sql.Value.EnterInvoice(creditInvoiceId))
            {
                var store = new SqlInvoiceWorkflowStore(sql.Value);
                var bytes = store.Load(lease);
                if (bytes == null)
                {
                    snapshot = new Source(true).Prepare(lease);
                    if (snapshot.Provider == null || snapshot.Provider.ProviderKey != route.Provider.ProviderKey ||
                        snapshot.Provider.TestMode != route.Provider.TestMode || snapshot.Provider.IssuerVat != route.Provider.IssuerVat)
                        throw new InvalidOperationException("Το πιστωτικό και η αρχική πληρωμή πρέπει να χρησιμοποιούν τον ίδιο πάροχο, περιβάλλον και εκδότη.");
                    snapshot.Provider = route.Provider;
                    snapshot.Payment = route;
                    store.Save(lease,Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(snapshot)));
                }
                else snapshot = JsonConvert.DeserializeObject<InvoiceWorkflowSnapshot>(Encoding.UTF8.GetString(bytes));
                if (snapshot.Payment == null || JsonConvert.SerializeObject(snapshot.Payment) != JsonConvert.SerializeObject(route))
                    throw new InvalidOperationException("Η αποθηκευμένη διαδρομή POS του πιστωτικού δεν συμφωνεί με την αρχική πληρωμή.");
            }
            var result = new ProviderPaymentService(sql.Value,new CurrentCredentials()).Refund(creditInvoiceId,originalInvoiceId,snapshot,
                retryDeclined:true,retryRejectedInvoice:true);
            if (result.Submission?.Accepted == true)
            {
                FiscalOperationRecord printed;
                using (var lease = sql.Value.EnterInvoice(creditInvoiceId))
                    printed = new FiscalPrintService(sql.Value,new SharedInvoicePrinting(() => settings.Value.DefaultPrinter)).Print(lease,
                        result.Submission.AttemptId,snapshot.PrintDestination,snapshot.PrintFormat,
                        () => SharedInvoicePrinting.Render(snapshot,result.Submission.Response,SharedInvoiceLaserReportRenderer.Render));
                ProjectRefund(creditInvoiceId,result,printed);
            }
            return result;
        }
        internal static ProviderPaymentResult RecoverRefund(Guid creditInvoiceId, Guid originalInvoiceId)
        {
            return new ProviderPaymentService(sql.Value,new CurrentCredentials()).Refund(creditInvoiceId,originalInvoiceId,null,recoveryOnly:true);
        }
        private static PaymentRoute ReadOriginalPaymentRoute(Guid originalInvoiceId)
        {
            using (var lease = sql.Value.EnterInvoice(originalInvoiceId))
            {
                var entry = new SqlFiscalHistoryStore(sql.Value).Load(lease,FiscalJournalFamily.Payment)
                    .LastOrDefault(a => a.Operation == "Payment" && a.PayloadFormat == "provider-payment.v2.json");
                if (entry == null) throw new InvalidOperationException("Δεν βρέθηκε η αρχική αποθηκευμένη πληρωμή GBridge.");
                var request = JsonConvert.DeserializeObject<ProviderPaymentAttemptRequest>(Encoding.UTF8.GetString(entry.RequestPayload));
                return JObject.Parse(request.WorkflowContext)["Route"].ToObject<PaymentRoute>();
            }
        }
        private static void ProjectRefund(Guid invoiceId, ProviderPaymentResult result, FiscalOperationRecord printed)
        {
            using (var db = new Data.DatabaseModel(Properties.Settings.Default.DBConnection))
            {
                var invoice = db.Invoices.Single(i => i.InvoiceId == invoiceId);
                var response = result.Submission.Response;
                if (!string.IsNullOrWhiteSpace(response.InvoiceSignature)) invoice.InvoiceSignature = response.InvoiceSignature;
                long mark;
                if (long.TryParse(response.Mark,out mark) && mark > 0)
                {
                    var row = db.MyDataInvoices.SingleOrDefault(i => i.InvoiceId == invoiceId);
                    SharedInvoicePrinting.RestoreIlydaProviderUrl(invoiceId, row, response);
                    if (row == null) { row = new Data.MyDataInvoice { MyDataInvoiceId = Guid.NewGuid(),InvoiceId = invoiceId,DateTimeSent = DateTime.Now }; db.Add(row); }
                    row.Mark = mark; row.Uid = response.Uid; row.Status = 3; row.QrCodeUrl = response.QrCodeUrl;
                    row.VerificationHash = response.VerificationHash; row.ProviderUrl = response.ProviderUrl;
                    row.InvoiceUrl = response.InvoiceUrl; row.Errors = "";
                }
                if (printed?.State == "HandedOff" || printed?.State == "Confirmed") invoice.IsPrinted = true;
                else if (printed != null && invoice.IsPrinted != true) invoice.IsPrinted = false;
                db.SaveChanges();
            }
        }
        internal static void ReconcilePrint(Guid id,Guid jobId,bool printed,string evidence)
        {
            if (!Program.AdminConnected) throw new InvalidOperationException("Απαιτείται σύνδεση διαχειριστή.");
            if (string.IsNullOrWhiteSpace(evidence)) throw new ArgumentException("Απαιτείται τεκμήριο έκβασης.");
            using (var lease = sql.Value.EnterInvoice(id))
            {
                new FiscalPrintService(sql.Value,new SharedInvoicePrinting(() => settings.Value.DefaultPrinter)).Reconcile(lease,jobId,printed,Program.CurrentUserName + ": " + evidence);
                // Reproject only an explicitly confirmed handoff. Rejected is evidence
                // for a later operator print action, never an automatic dispatch here.
                if (printed) Process(id,false);
            }
        }
    }
}
