using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Globalization;
using System.Text;
using System.Xml.Linq;
using ASFuelControl.Invoicing.Mapping;
using ASFuelControl.Invoicing.Persistence;
using Exedron.Invoicing.Adapters;
using Exedron.Invoicing.Adapters.Samtec;
using Exedron.Invoicing.Core;
using Exedron.Invoicing.Core.Models;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ASFuelControl.Invoicing
{
    public sealed class ProviderSubmissionResult
    {
        public Guid? AttemptId { get; internal set; }
        // NotSubmitted, Sending, Unknown, Queued, QueueFailed,
        // ReconciliationRequired, RetryAuthorized, Rejected or Accepted;
        // independent of print/payment.
        public string State { get; internal set; }
        public InvoiceResponse Response { get; internal set; }
        public bool Accepted => State == "Accepted" && Response != null && !Response.HasErrors;
    }
    public sealed class ProviderResendAssessment
    {
        public bool CanResend { get; internal set; }
        public bool RequiresAuthorization { get; internal set; }
        public string ProviderKey { get; internal set; }
        public string PreviousState { get; internal set; }
        public InvoiceCancellationStrategy CancellationStrategy { get; internal set; }
        public string Warning { get; internal set; }
    }

    // Synchronous on purpose: SqlFiscalDatabase's document lease is thread-affine.
    public sealed class ProviderSubmissionService
    {
        private const int MaximumAutomaticUnknownRecoveries = 2;
        private readonly SqlFiscalDatabase database;
        private readonly SqlFiscalHistoryStore history;
        private readonly SqlProviderSubmissionRecoveryStore recoveryAttempts;
        private readonly IProviderCredentialsResolver credentials;
        private readonly Func<ProviderRoute, HttpMessageHandler> transport;
        private readonly ICommunicationTokenCache communicationTokenCache;
        private readonly InvoiceAdapterFactory factory = new InvoiceAdapterFactory(new InvoiceTypeResolver());

        public ProviderSubmissionService(SqlFiscalDatabase database, IProviderCredentialsResolver credentials,
            Func<ProviderRoute, HttpMessageHandler> transport = null)
            : this(database, credentials, transport, new UserEnvironmentCommunicationTokenCache())
        {
        }

        public ProviderSubmissionService(SqlFiscalDatabase database, IProviderCredentialsResolver credentials,
            Func<ProviderRoute, HttpMessageHandler> transport,
            ICommunicationTokenCache communicationTokenCache)
        {
            this.database = database ?? throw new ArgumentNullException(nameof(database));
            this.credentials = credentials ?? throw new ArgumentNullException(nameof(credentials));
            this.transport = transport;
            this.communicationTokenCache = communicationTokenCache;
            history = new SqlFiscalHistoryStore(database);
            recoveryAttempts = new SqlProviderSubmissionRecoveryStore(database);
        }

        public ProviderSubmissionResult Send(Guid invoiceId, ProviderRoute route, IInvoiceSubmissionSource source,
            bool retryRejected = false)
        { return SendCore(invoiceId, route, source, retryRejected, null); }

        // Only the composed host workflow may cross signing -> direct myDATA.
        internal ProviderSubmissionResult SendAfterSigning(Guid invoiceId, ProviderRoute route,
            InvoiceWorkflowSnapshot source, Guid signingAttemptId, bool retryRejected = false)
        { return SendCore(invoiceId, route, source, retryRejected, signingAttemptId); }

        private ProviderSubmissionResult SendCore(Guid invoiceId, ProviderRoute route, IInvoiceSubmissionSource source,
            bool retryRejected, Guid? signingAttemptId)
        {
            using (var lease = database.EnterInvoice(invoiceId))
            {
                var previous = Latest(lease);
                if (IsLegacyITimologiaExternalIdConflict(previous))
                {
                    // Recover using the saved destination, even if the configured route changed.
                    return Recover(lease, invoiceId, previous);
                }
                bool retryable = previous != null && (previous.State == "Rejected" || previous.State == "RetryAuthorized");
                if (previous != null && !retryable)
                {
                    if (previous.State == "ReconciliationRequired")
                    {
                        var reconciliationRequired = Error(
                            "Ο πάροχος ή η ΑΑΔΕ ανέφερε ότι το παραστατικό υπάρχει ήδη. " +
                            "Χρησιμοποιήστε «Ανάκτηση διαβίβασης» για νέο έλεγχο της υπάρχουσας καταχώρισης.");
                        return Result(previous, reconciliationRequired);
                    }

                    int automaticRecoveryCount =
                        recoveryAttempts.ReadAutomaticRecoveryCount(previous);
                    if (AutomaticUnknownRecoveryLimitReached(previous,
                        automaticRecoveryCount))
                    {
                        InvoiceResponse recoveryLimit = Error(
                            "Η αυτόματη ανάκτηση διαβίβασης απέτυχε δύο φορές και σταμάτησε. " +
                            "Χρησιμοποιήστε «Ανάκτηση διαβίβασης» για νέο έλεγχο χωρίς νέα αποστολή.");
                        return Result(previous, recoveryLimit);
                    }

                    int nextRecoveryCount = automaticRecoveryCount + 1;
                    ProviderSubmissionResult recovered = Recover(lease,
                        invoiceId, previous);
                    return RecordAutomaticRecovery(lease, previous.AttemptId,
                        nextRecoveryCount, recovered);
                }
                if (previous != null && !retryRejected)
                    return Result(previous, Error(previous.State == "RetryAuthorized"
                        ? "The operator-authorized resend must be continued explicitly."
                        : "The previous attempt was rejected. An explicit corrected retry is required."));
                Require(route != null && source != null, "A route and host invoice source are required.");
                var workflow = source as InvoiceWorkflowSnapshot;
                bool previouslySigned = workflow?.SignedMyData != null && route.ProviderKey == InvoiceProviderCatalog.MyDataKey;
                if (previouslySigned)
                {
                    var store = new SqlInvoiceWorkflowStore(database);
                    byte[] bytes = store.Load(lease);
                    Require(bytes != null, "Missing saved authorization for the signed invoice.");
                    string json = Encoding.UTF8.GetString(bytes);
                    var approved = JsonConvert.DeserializeObject<InvoiceWorkflowSnapshot>(json);
                    Require(approved.SignedMyData != null && approved.SignedMyData.AdministratorId != Guid.Empty &&
                        approved.SignedMyData.AdministratorId == workflow.SignedMyData.AdministratorId &&
                        SamtecFiscalSigner.ValidSignature(approved.SignedMyData.Signature) &&
                        approved.SignedMyData.Signature == workflow.SignedMyData.Signature &&
                        approved.Signing?.AttemptId == signingAttemptId && approved.InvoiceId == invoiceId,
                        "The invoice's approved fiscal signature must match the saved workflow.");
                    // Send the approved invoice and enforce its pinned destination in Prepare.
                    source = approved;
                    workflow = approved;
                }
                // These stages are integrated in steps 6-8. Do not bypass an old/unknown
                // payment, signature, cancellation or print by switching the invoice provider.
                var signs = history.Load(lease, FiscalJournalFamily.Signing);
                if (signingAttemptId.HasValue)
                {
                    var snapshot = source as InvoiceWorkflowSnapshot;
                    Require(route?.ProviderKey == InvoiceProviderCatalog.MyDataKey && snapshot?.Signing != null &&
                        snapshot.Signing.AttemptId == signingAttemptId && signs.LastOrDefault()?.AttemptId == signingAttemptId &&
                        signs.Last().State == "Signed" && signs.Last().RequestPayload.SequenceEqual(snapshot.Signing.Payload),
                        "Direct myDATA requires the original workflow's durable signature.");
                }
                else
                {
                    bool rejectedSigningOnly = signs.Count > 0 && signs.All(item =>
                        item.State == FiscalSigningState.Rejected.ToString());
                    Require(signs.Count == 0 || rejectedSigningOnly,
                        "An unresolved or applied fiscal signature requires the composed workflow.");
                }
                Require(history.Load(lease, FiscalJournalFamily.Cancellation).Count == 0, "Existing Cancellation history requires reconciliation.");
                var prints = history.Load(lease, FiscalJournalFamily.Print);
                Require(prints.Count == 0 || previouslySigned && signingAttemptId.HasValue && prints.All(p => p.OriginalAttemptId == signingAttemptId),
                    "Existing Print history requires the complete fiscal workflow before submission.");
                var request = source.Prepare(invoiceId, route);
                Require(request?.Invoice != null && request.Invoice.InvoiceId == invoiceId && request.RequireIssuedIdentity,
                    "The host returned a different or unissued invoice.");
                Require(request.Company != null && request.Company.CompanyTaxId?.Trim() == route.IssuerVat,
                    "The invoice issuer does not match the selected route.");
                var model = new InvoiceBuilder(new InvoiceTypeResolver()).Build(request);
                Require(model.Issuer.Branch == route.IssuerBranch, "The invoice branch does not match the selected route.");
                bool pos = (model.PaymentMethods ?? new PaymentMethod[0]).Any(p => (int)p.Type == 7 || (int)p.Type == 8);
                bool authorizedResend = IsAuthorizedResend(
                    workflow, previous, route);
                var previousProviderSessions = history.Load(lease,FiscalJournalFamily.ProviderSession);
                bool supersededProviderSession = workflow?.PaymentMethodChanges?.Count > 0 &&
                    previousProviderSessions.Count > 0 && previousProviderSessions.All(item =>
                        item.Operation == "SignPayment" && (item.State == "Rejected" ||
                            item.State == "Cancelled" || item.State == "Expired" || item.State == ProviderPaymentAttemptStates.Superseded));
                Require(previousProviderSessions.Count == 0 || supersededProviderSession ||
                    authorizedResend,
                    "Existing ProviderSession history requires the complete fiscal workflow before submission.");
                var previousPayments = history.Load(lease,FiscalJournalFamily.Payment);
                bool supersededTerminalPayment = !pos && workflow?.Payment == null &&
                    workflow?.PaymentMethodChanges?.Count > 0 && previousPayments.Count > 0 &&
                    previousPayments.All(item => item.Operation == "Payment" &&
                        (item.State == "Declined" || item.State == "Failed" || item.State == ProviderPaymentAttemptStates.Superseded));
                bool approvedPreviousPayment = previousPayments.Count > 0 &&
                    previousPayments.All(item => item.Operation == "Payment" &&
                        (item.State == "Approved" || item.State == "Invoiced"));
                Require(previousPayments.Count == 0 || supersededTerminalPayment ||
                    authorizedResend && approvedPreviousPayment,
                    "Existing payment history requires the complete fiscal workflow before submission.");
                bool integratedSamtecPos = pos && signingAttemptId.HasValue &&
                    workflow?.Signing?.Scope?.SignerKey == SamtecFiscalSigner.Key;
                Require(!pos || integratedSamtecPos || previouslySigned || authorizedResend &&
                    approvedPreviousPayment,
                    "Card/IRIS issuance requires a configured payment workflow or a completed integrated Samtec transaction; no submission was attempted.");
                // Validate all channel-specific limitations before authentication or durable dispatch.
                IInvoicePayloadMapper payloadMapper =
                    factory.CreatePayloadMapper(route.ProviderKey);
                string currentPayload = payloadMapper.Serialize(model, invoiceId);
                string routingContext = Context(route, model);
                Guid? supersededDateRejection = null;
                if (previous != null)
                {
                    var previousContext = ReadContext(previous);
                    JObject currentContext = JObject.Parse(routingContext);
                    ProviderRoute previousRoute = previousContext["Route"]
                        .ToObject<ProviderRoute>();
                    string previousContextJson = previousContext.ToString(Formatting.None);
                    bool sameContext = previousContextJson == routingContext;
                    bool sameRoute = JToken.DeepEquals(
                        previousContext["Route"], currentContext["Route"]);
                    bool sameIdentity = JToken.DeepEquals(
                        previousContext["Identity"], currentContext["Identity"]);
                    bool rejectedForDate = IsIssueDateMismatchRejection(previous);
                    bool auditedDateReissue = rejectedForDate && IsAuditedIssueDateReissue(workflow,
                        previous.AttemptId, previousContext, currentContext, signs.Count != 0);
                    if (rejectedForDate && (!sameRoute || !sameIdentity) && !auditedDateReissue)
                        throw new InvoiceContinuationBlockedException("A date-rejected invoice requires a confirmed reissue for a new identity or destination.");
                    if (auditedDateReissue)
                    {
                        var submissions = history.Load(lease, FiscalJournalFamily.Submission).ToArray();
                        var blocker = SqlInvoiceWorkflowStore.FindIssueDateReissueBlocker(invoiceId, submissions, false);
                        Require(blocker == null, "An unresolved provider attempt still blocks the date reissue.");
                        supersededDateRejection = previous.AttemptId;
                    }
                    bool auditedForeignParty = IsAuditedForeignPartyCorrection(workflow,
                        previous, previousContext, currentContext, model);
                    bool routeAllowed = sameRoute || authorizedResend || auditedDateReissue;
                    bool identityChangeAuthorized = auditedDateReissue ||
                        auditedForeignParty;
                    bool identityAllowed = sameIdentity ||
                        identityChangeAuthorized;
                    bool confirmedNotFound = HasConfirmedRecoveryNotFound(
                        previous, previousRoute.ProviderKey);
                    bool unresolvedRetry = previous.State ==
                        "RetryAuthorized";
                    bool directMyDataRejection = previous.State == "Rejected" &&
                        previousRoute.ProviderKey ==
                            InvoiceProviderCatalog.MyDataKey;
                    if (unresolvedRetry || directMyDataRejection)
                    {
                        bool contextAllowed = confirmedNotFound || sameContext ||
                            routeAllowed && identityAllowed;
                        if (!contextAllowed)
                        {
                            string changeDetails =
                                DescribeRetryContextChanges(previousContext,
                                    currentContext);
                            string blockReason =
                                "Δεν είναι δυνατή η επανάληψη διαβίβασης, επειδή άλλαξε ο αρχικός τρόπος διαβίβασης ή η φορολογική ταυτότητα του παραστατικού." +
                                changeDetails +
                                " Επαναφέρετε τις αρχικές τιμές ή χρησιμοποιήστε την προβλεπόμενη διαδικασία ελεγχόμενης διόρθωσης.";
                            InvoiceContinuationBlockedException exception =
                                CreateContinuationBlock(lease, previous,
                                    blockReason);
                            throw exception;
                        }
                    }

                    bool sameProvider = string.Equals(
                        previousRoute.ProviderKey, route.ProviderKey,
                        StringComparison.Ordinal);
                    if (sameProvider)
                    {
                        byte[] previousPayloadBytes = previous.RequestPayload;
                        string previousPayload = Encoding.UTF8.GetString(
                            previousPayloadBytes);
                        var payloadComparer =
                            new SemanticInvoicePayloadComparer();
                        InvoicePayloadComparison payloadComparison =
                            payloadComparer.Compare(previousPayload,
                                currentPayload, previous.PayloadFormat);
                        string continuationState =
                            OriginalContinuationState(previous);
                        InvoiceProviderDefinition providerDefinition =
                            InvoiceProviderCatalog.Get(route.ProviderKey);
                        var continuationRequest =
                            new InvoiceContinuationRequest
                            {
                                Provider = providerDefinition,
                                PreviousState = continuationState,
                                Existence = confirmedNotFound
                                    ? InvoiceExistenceState.NotFound
                                    : InvoiceExistenceState.NotChecked,
                                Payload = payloadComparison,
                                UserConsented = previous.State ==
                                    "RetryAuthorized",
                                IdentityChangeAuthorized =
                                    identityChangeAuthorized
                            };
                        var continuationGuard =
                            new InvoiceContinuationGuard();
                        InvoiceContinuationDecision continuationDecision =
                            continuationGuard.Evaluate(continuationRequest);
                        bool continuationAllowed = continuationDecision.Action ==
                                InvoiceContinuationAction.Resend ||
                            continuationDecision.Action ==
                                InvoiceContinuationAction.ContinueExisting;
                        string changedValues = payloadComparison.ChangedPaths ==
                                null ||
                            payloadComparison.ChangedPaths.Length == 0
                                ? string.Empty
                                : " Μεταβληθέντα πεδία: " + string.Join(", ",
                                    payloadComparison.ChangedPaths) + ".";
                        if (!continuationAllowed)
                        {
                            string blockReason = continuationDecision.Reason +
                                changedValues;
                            InvoiceContinuationBlockedException exception =
                                CreateContinuationBlock(lease, previous,
                                    blockReason);
                            throw exception;
                        }
                    }
                }
                using (var provider = Open(route, routingContext, invoiceId, supersededDateRejection: supersededDateRejection))
                {
                    var response = provider.SendInvoice(model, invoiceId, null);
                    return Result(Latest(lease), response);
                }
            }
        }

        public ProviderSubmissionResult Recover(Guid invoiceId)
        {
            using (var lease = database.EnterInvoice(invoiceId))
            {
                var saved = Latest(lease);
                Require(saved != null, "There is no saved submission to recover. Reconcile legacy history separately.");
                int automaticRecoveryCount = saved.State == "Unknown"
                    ? recoveryAttempts.ReadAutomaticRecoveryCount(saved)
                    : 0;
                ProviderSubmissionResult recovered = Recover(lease,
                    invoiceId, saved);
                return RecordAutomaticRecovery(lease, saved.AttemptId,
                    automaticRecoveryCount, recovered);
            }
        }

        public ProviderResendAssessment GetResendAssessment(Guid invoiceId)
        {
            using (var lease = database.EnterInvoice(invoiceId))
                return AssessResend(Latest(lease));
        }

        public void AuthorizeResend(Guid invoiceId, string authorizedBy, string reason)
        {
            using (var lease = database.EnterInvoice(invoiceId))
            {
                var saved = Latest(lease);
                var assessment = AssessResend(saved);
                Require(assessment.CanResend, "The provider result does not permit an operator-authorized resend.");
                if (!assessment.RequiresAuthorization) return;
                new SqlProviderSubmissionResendStore(database).Authorize(lease, saved.AttemptId,
                    assessment.ProviderKey, authorizedBy, reason);
            }
        }

        // Read-only bridge for MappingContext.Parents. No credentials or provider call.
        // A legacy MARK or an uncertain cancellation is never upgraded to accepted evidence.
        public ParentEvidence LoadParentEvidence(Guid invoiceId)
        {
            using (var lease = database.EnterInvoice(invoiceId))
            {
                var saved = Latest(lease);
                Require(saved != null && saved.State == "Accepted", "Parent submission has not been durably accepted.");
                Require(!history.Load(lease, FiscalJournalFamily.Cancellation).Any(a => a.State != "Rejected" && a.State != "FailedBeforeDispatch"),
                    "Parent cancellation is accepted or unresolved; it cannot be correlated.");
                var route = ReadContext(saved)["Route"].ToObject<ProviderRoute>();
                var snapshot = JObject.Parse(saved.SnapshotJson);
                string value;
                if (route.ProviderKey == InvoiceProviderCatalog.MyDataKey)
                    value = XDocument.Parse((string)snapshot["ResponseXml"]).Descendants().Single(e => e.Name.LocalName == "invoiceMark").Value;
                else
                {
                    var response = JObject.Parse((string)snapshot["ResponseJson"]);
                    value = route.ProviderKey == InvoiceProviderCatalog.ITimologiaKey
                        ? (string)response["data"]?["mark"] : (string)response["invoiceMarking"]?["mark"];
                }
                long mark;
                Require(long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out mark) && mark > 0, "Parent acceptance has no valid MARK.");
                return new ParentEvidence { InvoiceId = invoiceId, IssuerVat = route.IssuerVat, IssuerBranch = route.IssuerBranch,
                    Environment = route.TestMode ? FiscalEnvironment.Test : FiscalEnvironment.Production,
                    Transmission = new TransmissionEvidence { Status = 3, Mark = mark } };
            }
        }

        // Rebuild the normalized response only from the immutable, accepted journal
        // evidence. This performs no authentication and no provider request.
        public static InvoiceResponse ReadAcceptedResponse(FiscalAttemptEvidence saved)
        {
            Require(saved != null && saved.Family == FiscalJournalFamily.Submission.ToString() && saved.State == "Accepted",
                "Accepted provider evidence is required.");
            var route = ReadAcceptedRoute(saved);
            var evidence = JObject.Parse(saved.SnapshotJson);
            InvoiceResponse response;
            switch (route.ProviderKey)
            {
                case InvoiceProviderCatalog.MyDataKey:
                    response = MyDataClient.MapResponse((string)evidence["ResponseXml"]);
                    break;
                case InvoiceProviderCatalog.ITimologiaKey:
                    var invoiceId = (Guid)evidence["InvoiceId"];
                    var responseJson = (string)evidence["PrintMetadataResponseJson"];
                    if (string.IsNullOrWhiteSpace(responseJson))
                        responseJson = (string)evidence["ResponseJson"];
                    response = ITimologiaInvoiceProvider.MapResponse(
                        responseJson,
                        invoiceId.ToString("N", CultureInfo.InvariantCulture));
                    break;
                case InvoiceProviderCatalog.DirectIlydaKey:
                    response = IlydaInvoiceProvider.MapResponse(JObject.Parse((string)evidence["ResponseJson"]));
                    break;
                default:
                    throw new InvalidOperationException("Unsupported saved provider route.");
            }
            Require(response != null && !response.HasErrors,
                "The accepted provider evidence could not be reconstructed.");
            return response;
        }

        // The saved route is the authoritative channel/environment for all
        // follow-up operations. Reading it performs no authentication or I/O.
        public static ProviderRoute ReadAcceptedRoute(FiscalAttemptEvidence saved)
        {
            Require(saved != null && saved.Family == FiscalJournalFamily.Submission.ToString() && saved.State == "Accepted",
                "Accepted provider evidence is required.");
            return ReadContext(saved)["Route"].ToObject<ProviderRoute>();
        }

        public void UploadIlydaPdf(Guid invoiceId, byte[] pdf)
        {
            using (var lease = database.EnterInvoice(invoiceId))
            {
                var saved = Latest(lease);
                Require(saved != null && saved.State == "Accepted", "PDF upload requires a durably accepted invoice.");
                var context = ReadContext(saved);
                var route = context["Route"].ToObject<ProviderRoute>();
                Require(route.ProviderKey == InvoiceProviderCatalog.DirectIlydaKey, "The saved route does not support Ilyda PDF upload.");
                using (var provider = Open(route, context.ToString(Formatting.None), invoiceId))
                    ((IInvoiceDocumentUpload)provider).UploadInvoiceDocument(invoiceId, pdf);
            }
        }

        private ProviderSubmissionResult Recover(IFiscalDocumentLease lease, Guid invoiceId, FiscalAttemptEvidence saved)
        {
            var context = ReadContext(saved);
            if (saved.State == "RetryAuthorized") return Result(saved, Error(
                "Η επανάληψη διαβίβασης έχει εγκριθεί από τον χειριστή. Επιλέξτε «Επανάληψη διαβίβασης» για να συνεχίσετε."));
            bool legacyMyDataError228 = IsLegacyMyDataError228(saved);
            if (saved.State == "Rejected" && !legacyMyDataError228 && !IsLegacyITimologiaExternalIdConflict(saved)) return Result(saved, Error(
                "Η προηγούμενη προσπάθεια απορρίφθηκε. Η ανάκτηση κατάστασης δεν κάνει νέα αποστολή. " +
                "Επιλέξτε «Επανάληψη διαβίβασης» για νέα προσπάθεια με το διορθωμένο αίτημα."));
            var route = context["Route"].ToObject<ProviderRoute>();
            using (var provider = Open(route, context.ToString(Formatting.None), invoiceId))
            {
                var response = ((IInvoiceProviderRecovery)provider).RecoverInvoice(invoiceId);
                return Result(Latest(lease), response);
            }
        }

        private ProviderSubmissionResult RecordAutomaticRecovery(
            IFiscalDocumentLease lease, Guid attemptId, int count,
            ProviderSubmissionResult recovered)
        {
            if (recovered.State != "Unknown" || count < 1)
            {
                return recovered;
            }

            recoveryAttempts.RecordAutomaticRecoveryCount(lease, attemptId,
                count);
            FiscalAttemptEvidence updated = Latest(lease);
            return Result(updated, recovered.Response);
        }

        private static bool AutomaticUnknownRecoveryLimitReached(
            FiscalAttemptEvidence saved, int automaticRecoveryCount)
        {
            if (saved.State != "Unknown")
            {
                return false;
            }

            return automaticRecoveryCount >=
                MaximumAutomaticUnknownRecoveries;
        }

        internal IInvoiceProvider Open(ProviderRoute route, string routingContext, Guid invoiceId, PaymentRoute paymentRoute = null,
            Guid? supersededDateRejection = null)
        {
            var secret = credentials.Resolve(route);
            Require(secret != null, "Credentials for the original provider route are unavailable.");
            var logger = new InvoiceLogger(new SqlEvidenceLogger(database), invoiceId);
            var handler = transport?.Invoke(route);
            switch (route.ProviderKey)
            {
                case InvoiceProviderCatalog.MyDataKey:
                    Require(!string.IsNullOrWhiteSpace(secret.SubscriptionKey), "The original myDATA subscription key is unavailable.");
                    return new MyDataClient(new MyDataOptions { TestMode = route.TestMode, BaseUrl = route.MyDataBaseUrl,
                        UserId = route.Account, SubscriptionKey = secret.SubscriptionKey, Logger = logger,
                        Store = new SqlMyDataSubmissionStore(database, routingContext) }, new InvoiceXmlSerializer(), handler);
                case InvoiceProviderCatalog.ITimologiaKey:
                    Require(!string.IsNullOrWhiteSpace(secret.MasterToken), "The original iTimologia master token is unavailable.");
                    return new ITimologiaInvoiceProvider(new ITimologiaProviderOptions { TestMode = route.TestMode,
                        IssuerVat = route.IssuerVat, SubscriptionId = route.Account, MasterToken = secret.MasterToken,
                        PosTerminalId = paymentRoute?.TerminalId, PosSignatureFormat = paymentRoute?.ITimologiaSignatureFormat ?? 0,
                        Logger = logger, SubmissionStore = new SqlITimologiaSubmissionStore(database, routingContext),
                        TokenCache = communicationTokenCache }, handler);
                case InvoiceProviderCatalog.DirectIlydaKey:
                    Require(!string.IsNullOrWhiteSpace(secret.ApiKey) || !string.IsNullOrWhiteSpace(secret.Password),
                        "The original Ilyda credentials are unavailable.");
                    return new IlydaInvoiceProvider(new IlydaProviderOptions { TestMode = route.TestMode, IssuerVat = route.IssuerVat,
                        ApiKey = secret.ApiKey, UserName = route.Account, Password = secret.Password, Logger = logger,
                        PosTerminalId = paymentRoute?.TerminalId, NspProtocol = paymentRoute?.IlydaProtocol,
                        PosStore = paymentRoute == null ? null : new SqlIlydaPosStore(database),
                        Store = new SqlIlydaSubmissionStore(database, routingContext, supersededDateRejection), XmlSerializer = new InvoiceXmlSerializer() }, handler);
                default: throw new InvalidOperationException("Unsupported saved provider route.");
            }
        }

        private FiscalAttemptEvidence Latest(IFiscalDocumentLease lease) => history.Load(lease, FiscalJournalFamily.Submission).LastOrDefault();
        private static ProviderResendAssessment AssessResend(FiscalAttemptEvidence saved)
        {
            var result = new ProviderResendAssessment { PreviousState = saved?.State };
            if (saved == null || saved.Family != FiscalJournalFamily.Submission.ToString()) return result;
            var route = ReadContext(saved)["Route"].ToObject<ProviderRoute>();
            result.ProviderKey = route.ProviderKey;
            InvoiceProviderDefinition definition = InvoiceProviderCatalog.Get(
                route.ProviderKey);
            result.CancellationStrategy = definition.CancellationStrategy;
            if (saved.State == "RetryAuthorized")
            {
                result.CanResend = true;
                result.Warning = "Η επανάληψη έχει ήδη εγκριθεί και δεν ολοκληρώθηκε. " +
                    "Θα δημιουργηθεί νέο αίτημα από τα τρέχοντα στοιχεία και τις τρέχουσες ρυθμίσεις.";
                return result;
            }
            if (saved.State == "Unknown" || saved.State == "Sending")
            {
                if (route.ProviderKey == InvoiceProviderCatalog.ITimologiaKey &&
                    !HasConfirmedITimologiaNotFound(saved))
                {
                    return result;
                }
                result.CanResend = result.RequiresAuthorization = true;
                string identityRule = route.ProviderKey ==
                    InvoiceProviderCatalog.MyDataKey
                        ? "Το myDATA αναγνωρίζει το παραστατικό από ΑΦΜ εκδότη, ημερομηνία, υποκατάστημα, τύπο, σειρά, ΑΑ και τύπο απόκλισης. "
                        : "Ο πάροχος αναγνωρίζει το παραστατικό από το σταθερό InvoiceId και μπορεί να επιστρέψει ότι υπάρχει ήδη. ";
                result.Warning = "Δεν επιβεβαιώθηκε η έκβαση της προηγούμενης διαβίβασης. " +
                    identityRule +
                    "Η νέα προσπάθεια επιτρέπεται μόνο αν η σημασιολογική σύγκριση επιβεβαιώσει τα ίδια στοιχεία. " +
                    "Αν οι τιμές έχουν αλλάξει, η αποστολή θα αποκλειστεί: πρώτα ανακτήστε την προηγούμενη έκβαση και, αν έχει εκδοθεί, ακυρώστε το MARK ή επιλέξτε τύπο ακυρωτικού παρόχου πριν από επανέκδοση. " +
                    "Η προηγούμενη προσπάθεια θα παραμείνει στο ιστορικό. Να συνεχιστεί ο έλεγχος και η νέα προσπάθεια;";
            }
            return result;
        }
        private static bool HasConfirmedITimologiaNotFound(
            FiscalAttemptEvidence saved)
        {
            return HasConfirmedRecoveryNotFound(saved,
                InvoiceProviderCatalog.ITimologiaKey);
        }
        private static bool HasConfirmedRecoveryNotFound(
            FiscalAttemptEvidence saved, string providerKey)
        {
            try
            {
                JObject evidence = JObject.Parse(saved.SnapshotJson);
                if (providerKey == InvoiceProviderCatalog.ITimologiaKey)
                {
                    return (int?)evidence["StatusCode"] == 404;
                }
                if (providerKey == InvoiceProviderCatalog.MyDataKey)
                {
                    return (int?)evidence["HttpStatus"] == 404;
                }
                if (providerKey == InvoiceProviderCatalog.DirectIlydaKey)
                {
                    string queueState = (string)evidence["QueueState"];
                    return string.Equals(queueState, "HTTP 404",
                        StringComparison.Ordinal);
                }
                return false;
            }
            catch (JsonException)
            {
                return false;
            }
        }
        private static string OriginalContinuationState(
            FiscalAttemptEvidence previous)
        {
            if (previous.State != "RetryAuthorized")
            {
                return previous.State;
            }

            JObject evidence = JObject.Parse(previous.SnapshotJson);
            string originalState = (string)evidence[
                "OperatorResendAuthorization"]?["PreviousState"];
            return string.IsNullOrWhiteSpace(originalState)
                ? previous.State
                : originalState;
        }
        private InvoiceContinuationBlockedException CreateContinuationBlock(
            IFiscalDocumentLease lease,
            FiscalAttemptEvidence previous, string reason)
        {
            if (previous.State == "RetryAuthorized")
            {
                var resendStore =
                    new SqlProviderSubmissionResendStore(database);
                resendStore.Revoke(lease, previous.AttemptId, reason);
            }
            return new InvoiceContinuationBlockedException(reason);
        }
        private static string DescribeRetryContextChanges(
            JObject previousContext, JObject currentContext)
        {
            var changes = new List<string>();
            JObject previousRoute = previousContext?["Route"] as JObject;
            JObject currentRoute = currentContext?["Route"] as JObject;
            AddChangedField(changes, previousRoute, currentRoute,
                "ProviderKey", "πάροχος");
            AddChangedField(changes, previousRoute, currentRoute,
                "TestMode", "περιβάλλον δοκιμών/παραγωγής");
            AddChangedField(changes, previousRoute, currentRoute,
                "IssuerVat", "ΑΦΜ εκδότη");
            AddChangedField(changes, previousRoute, currentRoute,
                "IssuerBranch", "υποκατάστημα εκδότη");
            AddChangedField(changes, previousRoute, currentRoute,
                "CredentialProfile", "προφίλ διαπιστευτηρίων");
            AddChangedField(changes, previousRoute, currentRoute,
                "Account", "λογαριασμός παρόχου");
            AddChangedField(changes, previousRoute, currentRoute,
                "MyDataBaseUrl", "διεύθυνση υπηρεσίας myDATA");
            AddChangedField(changes, previousRoute, currentRoute,
                "SoftwareLicence", "άδεια λογισμικού παρόχου");

            JObject previousIdentity = previousContext?["Identity"] as JObject;
            JObject currentIdentity = currentContext?["Identity"] as JObject;
            AddChangedField(changes, previousIdentity, currentIdentity,
                "Series", "σειρά");
            AddChangedField(changes, previousIdentity, currentIdentity,
                "AA", "αριθμός");
            AddChangedField(changes, previousIdentity, currentIdentity,
                "IssueDate", "ημερομηνία έκδοσης");
            AddChangedField(changes, previousIdentity, currentIdentity,
                "InvoiceType", "τύπος myDATA");

            if (changes.Count == 0)
            {
                return string.Empty;
            }

            string changedFields = string.Join(", ", changes);
            return " Μεταβλήθηκαν: " + changedFields + ".";
        }
        private static void AddChangedField(List<string> changes,
            JObject previous, JObject current, string field, string label)
        {
            JToken previousValue = previous?[field];
            JToken currentValue = current?[field];
            bool sameValue = JToken.DeepEquals(previousValue, currentValue);
            if (!sameValue)
            {
                changes.Add(label);
            }
        }
        private static bool IsAuthorizedResend(
            InvoiceWorkflowSnapshot workflow, FiscalAttemptEvidence previous,
            ProviderRoute route)
        {
            InvoiceSubmissionReceiverChange change =
                workflow?.SubmissionReceiverChanges?.LastOrDefault();
            bool retryable = previous?.State == "Rejected" ||
                previous?.State == "RetryAuthorized";
            if (change == null || !retryable ||
                route == null)
            {
                return false;
            }

            return change.PreviousAttemptId == previous.AttemptId &&
                string.Equals(change.ProviderKey, route.ProviderKey,
                    StringComparison.Ordinal) &&
                string.Equals(change.Account, route.Account,
                    StringComparison.Ordinal) &&
                change.TestMode == route.TestMode;
        }
        public static bool IsLegacyITimologiaExternalIdConflict(FiscalAttemptEvidence saved)
        {
            if (saved?.State != "Rejected" || saved.Family != "Submission" ||
                saved.Scope?.StartsWith(InvoiceProviderCatalog.ITimologiaKey + "|", StringComparison.Ordinal) != true)
            {
                return false;
            }
            var attempt = JsonConvert.DeserializeObject<ITimologiaSubmissionAttempt>(saved.SnapshotJson);
            return attempt != null && ITimologiaSubmissionAttempt.IsExternalIdTaken(attempt.StatusCode, attempt.ResponseJson);
        }

        public static bool IsLegacyMyDataError228(
            FiscalAttemptEvidence saved)
        {
            if (saved == null ||
                saved.Family != FiscalJournalFamily.Submission.ToString() ||
                saved.State != "Rejected" ||
                string.IsNullOrWhiteSpace(saved.Scope) ||
                !saved.Scope.StartsWith(
                    InvoiceProviderCatalog.MyDataKey + "|",
                    StringComparison.Ordinal))
            {
                return false;
            }

            try
            {
                JObject evidence = JObject.Parse(saved.SnapshotJson);
                string responseXml = (string)evidence["ResponseXml"];
                if (string.IsNullOrWhiteSpace(responseXml))
                {
                    return false;
                }

                XDocument responseDocument = XDocument.Parse(responseXml);
                string reconciliationUid;
                string reconciliationMark;
                bool error228 = MyDataClient.TryReadError228(
                    responseDocument, out reconciliationUid,
                    out reconciliationMark);
                return error228 &&
                    !string.IsNullOrWhiteSpace(reconciliationUid) &&
                    !string.IsNullOrWhiteSpace(reconciliationMark);
            }
            catch (Exception exception) when (
                exception is JsonException ||
                exception is System.Xml.XmlException)
            {
                return false;
            }
        }
        public static bool IsIssueDateMismatchRejection(FiscalAttemptEvidence saved)
        {
            if (saved == null || saved.Family != FiscalJournalFamily.Submission.ToString() ||
                saved.State != "Rejected") return false;
            JObject context;
            JObject evidence;
            try
            {
                context = ReadContext(saved);
                evidence = JObject.Parse(saved.SnapshotJson);
            }
            catch (Exception ex) when (ex is JsonException || ex is InvalidOperationException)
            {
                return false;
            }
            var route = context["Route"].ToObject<ProviderRoute>();
            if (route == null)
                return false;

            // Use the retained response rather than a provider-specific envelope.
            // This covers every invoicing-provider adapter, including plain-text,
            // nested JSON and future provider error wrappers. Direct myDATA is not
            // a provider route and deliberately remains outside this recovery.
            var text = saved.SnapshotJson.ToLowerInvariant();
            bool dispatchDate = new[] { "dispatchdate", "dispatch_date",
                "dispatch date", "ημερομηνία διακίνησης",
                "ημερομηνία αποστολής" }.Any(value => text.Contains(value));
            bool dispatchDateCode = evidence.DescendantsAndSelf()
                .OfType<JProperty>().Any(property =>
                    string.Equals(property.Name, "code",
                        StringComparison.OrdinalIgnoreCase) &&
                    string.Equals((string)property.Value, "280",
                        StringComparison.OrdinalIgnoreCase)) ||
                text.Contains("<code>280</code>") ||
                text.Contains("280 - dispatchdate");
            bool currentDate = new[] { "current date", "today", "same date", "τρέχουσ",
                "σημεριν", "ίδια ημερομηνία" }.Any(value => text.Contains(value));
            if (dispatchDateCode && dispatchDate && currentDate)
            {
                return true;
            }

            if (route.ProviderKey == InvoiceProviderCatalog.MyDataKey)
            {
                return false;
            }

            bool issueDate = new[] { "issuedate", "issue_date", "issue date", "issued date",
                "date mismatch", "ημερομηνία έκδοσης", "ημ/νία έκδοσης" }
                .Any(value => text.Contains(value));
            bool documentedDateCode = evidence.DescendantsAndSelf().OfType<JProperty>().Any(property =>
                string.Equals(property.Name,"code",StringComparison.OrdinalIgnoreCase) &&
                string.Equals((string)property.Value,"ER-30",StringComparison.OrdinalIgnoreCase));
            return documentedDateCode || issueDate && currentDate;
        }
        public static bool HasSameIssuerAndEnvironment(ProviderRoute previous, ProviderRoute current)
        {
            return previous != null && current != null && previous.IssuerVat == current.IssuerVat &&
                previous.IssuerBranch == current.IssuerBranch && previous.TestMode == current.TestMode;
        }

        private static bool IsAuditedIssueDateReissue(InvoiceWorkflowSnapshot workflow, Guid previousAttemptId,
            JObject previousContext, JObject currentContext, bool hasSigningHistory)
        {
            var change = workflow?.IssueDateReissues?.LastOrDefault();
            if (change == null || previousContext == null || currentContext == null ||
                (change.RejectedSubmissionAttemptId.HasValue && change.RejectedSubmissionAttemptId != previousAttemptId))
                return false;
            bool sameRoute = JToken.DeepEquals(previousContext["Route"], currentContext["Route"]);
            if (!sameRoute)
            {
                if (hasSigningHistory || workflow.Signing != null || workflow.Payment != null ||
                    change.RejectedSubmissionAttemptId != previousAttemptId ||
                    !HasSameIssuerAndEnvironment(change.PreviousProvider, change.Provider))
                    return false;

                var previousProvider = JObject.FromObject(change.PreviousProvider);
                var currentProvider = JObject.FromObject(change.Provider);
                if (!JToken.DeepEquals(previousProvider, previousContext["Route"]) ||
                    !JToken.DeepEquals(currentProvider, currentContext["Route"]))
                    return false;
            }
            var previous = previousContext["Identity"] as JObject;
            var current = currentContext["Identity"] as JObject;
            if (previous == null || current == null) return false;
            var previousSeries = string.IsNullOrWhiteSpace(change.PreviousSeries) ? "0" : change.PreviousSeries;
            var currentSeries = string.IsNullOrWhiteSpace(change.Series) ? "0" : change.Series;
            return string.Equals((string)previous["Series"],previousSeries,StringComparison.Ordinal) &&
                string.Equals((string)previous["AA"],change.PreviousNumber.ToString(CultureInfo.InvariantCulture),StringComparison.Ordinal) &&
                MatchesIssueDate(previous["IssueDate"], change.PreviousIssueDate) &&
                string.Equals((string)current["Series"],currentSeries,StringComparison.Ordinal) &&
                string.Equals((string)current["AA"],change.Number.ToString(CultureInfo.InvariantCulture),StringComparison.Ordinal) &&
                MatchesIssueDate(current["IssueDate"], change.IssueDate) &&
                string.Equals((string)previous["InvoiceType"],change.InvoiceType,StringComparison.Ordinal) &&
                string.Equals((string)current["InvoiceType"],change.InvoiceType,StringComparison.Ordinal);
        }

        private static bool MatchesIssueDate(JToken stored, DateTime expected)
        {
            if (stored?.Type == JTokenType.Date)
                return (DateTime)stored == expected;

            DateTime parsed;
            return stored?.Type == JTokenType.String && DateTime.TryParse((string)stored,
                CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out parsed) && parsed == expected;
        }
        private static bool IsAuditedForeignPartyCorrection(
            InvoiceWorkflowSnapshot workflow, FiscalAttemptEvidence previousAttempt,
            JObject previousContext, JObject currentContext, InvoiceModel currentModel)
        {
            InvoiceForeignPartyCorrection change =
                workflow?.ForeignPartyCorrections?.LastOrDefault();
            if (change == null || previousAttempt?.State != "Rejected" ||
                previousContext == null || currentContext == null ||
                currentModel?.CounterPart == null)
            {
                return false;
            }

            string evidence = previousAttempt.SnapshotJson ?? string.Empty;
            bool invalidGreekVat = evidence.IndexOf("<code>202</code>",
                    StringComparison.OrdinalIgnoreCase) >= 0 &&
                evidence.IndexOf("Invalid Greek VAT number",
                    StringComparison.OrdinalIgnoreCase) >= 0;
            bool sameRoute = JToken.DeepEquals(previousContext["Route"],
                currentContext["Route"]);
            JObject previousIdentity = previousContext["Identity"] as JObject;
            JObject currentIdentity = currentContext["Identity"] as JObject;
            if (!invalidGreekVat || !sameRoute || previousIdentity == null ||
                currentIdentity == null)
            {
                return false;
            }

            bool sameIssuedIdentity =
                JToken.DeepEquals(previousIdentity["Series"], currentIdentity["Series"]) &&
                JToken.DeepEquals(previousIdentity["AA"], currentIdentity["AA"]) &&
                JToken.DeepEquals(previousIdentity["IssueDate"],
                    currentIdentity["IssueDate"]);
            bool matchesAudit =
                string.Equals((string)previousIdentity["InvoiceType"],
                    change.PreviousInvoiceType, StringComparison.Ordinal) &&
                string.Equals((string)currentIdentity["InvoiceType"],
                    change.InvoiceType, StringComparison.Ordinal) &&
                string.Equals(currentModel.CounterPart.VATNumber, change.VatNumber,
                    StringComparison.OrdinalIgnoreCase) &&
                string.Equals(currentModel.CounterPart.Country, change.Country,
                    StringComparison.OrdinalIgnoreCase) &&
                string.Equals(change.PreviousCountry, "GR",
                    StringComparison.OrdinalIgnoreCase);
            return sameIssuedIdentity && matchesAudit;
        }
        private static JObject ReadContext(FiscalAttemptEvidence saved)
        {
            string json = (string)JObject.Parse(saved.SnapshotJson)["RoutingContext"];
            Require(!string.IsNullOrWhiteSpace(json),
                "Η αποθηκευμένη προσπάθεια δεν διαθέτει επαληθευμένα ιστορικά στοιχεία διαβίβασης. Εκτελέστε πρώτα ανάκτηση ή συμφωνία της προσπάθειας.");
            var value = JObject.Parse(json);
            Require((int?)value["Version"] == 1 && value["Route"] != null && value["Identity"] != null,
                "Τα ιστορικά στοιχεία διαβίβασης δεν υποστηρίζονται ή δεν είναι πλήρη.");
            var route = value["Route"].ToObject<ProviderRoute>();
            Require(saved.Scope.StartsWith(route.ProviderKey + "|", StringComparison.Ordinal),
                "Τα ιστορικά στοιχεία του παρόχου δεν συμφωνούν με την αποθηκευμένη προσπάθεια.");
            return value;
        }
        internal static string Context(ProviderRoute route, InvoiceModel model) => JsonConvert.SerializeObject(new
        {
            Version = 1, Route = route,
            Identity = new { model.InvoiceHeader.Series, model.InvoiceHeader.AA, model.InvoiceHeader.IssueDate, model.InvoiceHeader.InvoiceType }
        });
        internal static ProviderSubmissionResult Result(FiscalAttemptEvidence saved, InvoiceResponse response)
        {
            string state = saved?.State ?? "NotSubmitted";
            if (state != "Accepted" && response != null && !response.HasErrors)
                response = Error("The provider response has not been durably confirmed. Recover the saved attempt before continuing.");
            return new ProviderSubmissionResult { AttemptId = saved?.AttemptId, State = state,
                Response = response ?? Error("The provider returned no confirmed response.") };
        }
        private static InvoiceResponse Error(string message) => new InvoiceResponse { Errors = new[] { message }, Warnings = new string[0] };
        private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
        internal sealed class InvoiceLogger : IRequestResponseLogger
        {
            private readonly IRequestResponseLogger inner;
            private readonly Guid invoiceId;
            internal InvoiceLogger(IRequestResponseLogger inner, Guid invoiceId) { this.inner = inner; this.invoiceId = invoiceId; }
            public void RequestStarted(InvoiceRequestLog entry) { entry.InvoiceId = invoiceId; inner.RequestStarted(entry); }
            public void ResponseReceived(InvoiceResponseLog entry) { inner.ResponseReceived(entry); }
        }
    }
}
