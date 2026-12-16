using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Exedron.Invoicing.Core;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ASFuelControl.Invoicing.Persistence
{
    public sealed class SqlInvoiceWorkflowStore
    {
        private readonly SqlFiscalDatabase database;
        public SqlInvoiceWorkflowStore(SqlFiscalDatabase database) { this.database = database; }
        public byte[] Load(IFiscalDocumentLease lease)
        {
            return database.Locked(lease, (held, tx) => {
                using (var command = SqlFiscalDatabase.Command(held.Connection, tx,
                    lease.Document.Kind == FiscalDocumentKind.Invoice ? SqlStatements.ReadWorkflow : SqlStatements.ReadDocumentWorkflow,
                    "@id", lease.Document.DocumentId, "@kind", (int)lease.Document.Kind))
                using (var reader = command.ExecuteReader())
                {
                    if (!reader.Read()) return null;
                    var bytes = (byte[])reader[0];
                    if (SqlFiscalDatabase.Hash(bytes) != reader.GetString(1)) throw new InvalidDataException("Workflow fingerprint mismatch.");
                    return bytes;
                }
            });
        }
        public void Save(IFiscalDocumentLease lease, byte[] snapshot)
        {
            if (snapshot == null || snapshot.Length == 0) throw new ArgumentException("Workflow snapshot required.");
            database.Locked(lease, (held, tx) => {
                using (var command = SqlFiscalDatabase.Command(held.Connection, tx,
                    lease.Document.Kind == FiscalDocumentKind.Invoice ? SqlStatements.InsertWorkflow : SqlStatements.InsertDocumentWorkflow,
                    "@kind", (int)lease.Document.Kind,
                    "@id", lease.Document.DocumentId, "@payload", snapshot, "@hash", SqlFiscalDatabase.Hash(snapshot),
                    "@now", DateTime.UtcNow, "@token", lease.FencingToken)) command.ExecuteNonQuery();
                return true;
            });
        }
        public void AttachSignedMyData(IFiscalDocumentLease lease, byte[] original, byte[] updated, string signature)
        {
            RequireInvoice(lease);
            string originalHash = original == null ? null : SqlFiscalDatabase.Hash(original);
            string updatedHash = SqlFiscalDatabase.Hash(updated);
            bool Attach(SqlFiscalDatabase.Lease held, System.Data.SqlClient.SqlTransaction transaction)
            {
                using (var command = SqlFiscalDatabase.Command(held.Connection, transaction, SqlStatements.AttachSignedMyData,
                    "@id", lease.Document.DocumentId, "@expected", original, "@expectedHash", originalHash,
                    "@payload", updated, "@hash", updatedHash, "@token", lease.FencingToken, "@now", DateTime.UtcNow, "@signature", signature))
                {
                    command.ExecuteNonQuery();
                }
                return true;
            }
            database.Locked(lease, Attach);
        }

        // Authentication can fail before the first attempt is created. Only that
        // unused connection may follow configuration changes; invoice input stays frozen.
        public byte[] RefreshProviderConnection(IFiscalDocumentLease lease, byte[] expectedSnapshot, string providerJson)
        {
            RequireInvoice(lease);
            JObject workflow;
            using (var reader = new JsonTextReader(new StringReader(Encoding.UTF8.GetString(expectedSnapshot)))
                { DateParseHandling = DateParseHandling.None, FloatParseHandling = FloatParseHandling.Decimal })
                workflow = JObject.Load(reader);
            var previous = workflow["Provider"] as JObject;
            var configured = JObject.Parse(providerJson);
            if (previous == null || string.IsNullOrWhiteSpace((string)configured["Account"]) ||
                string.IsNullOrWhiteSpace((string)configured["CredentialProfile"])) throw new InvalidOperationException("A configured provider connection is required.");
            var oldScope = (JObject)previous.DeepClone(); var newScope = (JObject)configured.DeepClone();
            foreach (var field in new[] { "Account", "CredentialProfile", "SoftwareLicence" })
            { oldScope.Remove(field); newScope.Remove(field); }
            if (!JToken.DeepEquals(oldScope,newScope)) throw new InvalidOperationException("Provider, environment, issuer and endpoint must match the saved invoice.");
            if (JToken.DeepEquals(previous,configured)) return expectedSnapshot;
            var payment = workflow["Payment"] as JObject;
            if (payment != null)
            {
                if (!JToken.DeepEquals(payment["Provider"],previous)) throw new InvalidOperationException("The saved POS connection does not match the invoice.");
                payment["Provider"] = configured.DeepClone();
            }
            var changes = workflow["PreviousProviderConnections"] as JArray ?? new JArray();
            changes.Add(new JObject { ["Provider"] = previous.DeepClone(), ["ChangedUtc"] = DateTime.UtcNow });
            workflow["PreviousProviderConnections"] = changes;
            workflow["Provider"] = configured;
            var updated = Encoding.UTF8.GetBytes(workflow.ToString(Formatting.None));
            return database.Locked(lease, (held, tx) => {
                using (var command = SqlFiscalDatabase.Command(held.Connection, tx, SqlStatements.RefreshWorkflowConnection,
                    "@id", lease.Document.DocumentId, "@expected", expectedSnapshot, "@expectedHash", SqlFiscalDatabase.Hash(expectedSnapshot),
                    "@payload", updated, "@hash", SqlFiscalDatabase.Hash(updated), "@token", lease.FencingToken)) command.ExecuteNonQuery();
                return updated;
            });
        }
        // A definitive device rejection proves that the saved request was not
        // signed. This is the only point at which recalculated invoice values may
        // replace the workflow snapshot before a new signing attempt is created.
        public byte[] ReplaceAfterRejectedSigning(IFiscalDocumentLease lease,
            byte[] expectedSnapshot, byte[] replacementSnapshot)
        {
            RequireInvoice(lease);
            if (expectedSnapshot == null || expectedSnapshot.Length == 0 ||
                replacementSnapshot == null || replacementSnapshot.Length == 0)
                throw new ArgumentException("Both workflow snapshots are required.");
            return database.Locked(lease,(held,tx) => {
                using (var command = SqlFiscalDatabase.Command(held.Connection,tx,
                    SqlStatements.ReplaceWorkflowAfterRejectedSigning,
                    "@id",lease.Document.DocumentId,"@expected",expectedSnapshot,
                    "@expectedHash",SqlFiscalDatabase.Hash(expectedSnapshot),
                    "@payload",replacementSnapshot,"@hash",SqlFiscalDatabase.Hash(replacementSnapshot),
                    "@token",lease.FencingToken)) command.ExecuteNonQuery();
                return replacementSnapshot;
            });
        }
        public byte[] ReplaceAfterRejectedSubmission(IFiscalDocumentLease lease,
            byte[] expectedSnapshot, byte[] replacementSnapshot)
        {
            RequireInvoice(lease);
            if (expectedSnapshot == null || expectedSnapshot.Length == 0 ||
                replacementSnapshot == null || replacementSnapshot.Length == 0)
            {
                throw new ArgumentException("Both workflow snapshots are required.");
            }

            string expectedHash = SqlFiscalDatabase.Hash(expectedSnapshot);
            string replacementHash = SqlFiscalDatabase.Hash(replacementSnapshot);
            return database.Locked(lease, (held, tx) =>
            {
                using (var command = SqlFiscalDatabase.Command(held.Connection, tx,
                    SqlStatements.ReplaceWorkflowAfterRejectedSubmission,
                    "@id", lease.Document.DocumentId,
                    "@expected", expectedSnapshot,
                    "@expectedHash", expectedHash,
                    "@payload", replacementSnapshot,
                    "@hash", replacementHash,
                    "@token", lease.FencingToken))
                {
                    command.ExecuteNonQuery();
                }

                return replacementSnapshot;
            });
        }
        public byte[] ReplaceAfterMyDieselDetachment(IFiscalDocumentLease lease,
            byte[] expectedSnapshot, byte[] replacementSnapshot)
        {
            RequireInvoice(lease);
            if (expectedSnapshot == null || expectedSnapshot.Length == 0 ||
                replacementSnapshot == null || replacementSnapshot.Length == 0)
            {
                throw new ArgumentException("Both workflow snapshots are required.");
            }

            string expectedHash = SqlFiscalDatabase.Hash(expectedSnapshot);
            string replacementHash = SqlFiscalDatabase.Hash(replacementSnapshot);
            return database.Locked(lease, (held, transaction) =>
            {
                using (var command = SqlFiscalDatabase.Command(held.Connection, transaction,
                    SqlStatements.ReplaceWorkflowAfterMyDieselDetachment,
                    "@id", lease.Document.DocumentId,
                    "@expected", expectedSnapshot,
                    "@expectedHash", expectedHash,
                    "@payload", replacementSnapshot,
                    "@hash", replacementHash,
                    "@token", lease.FencingToken))
                {
                    command.ExecuteNonQuery();
                }

                return replacementSnapshot;
            });
        }
        // A direct-pump invoice-delivery that never completed issuance may be
        // dispatched on a later day. The host invoice row is deliberately not
        // updated: only the fingerprinted workflow payload changes under the
        // database guards in ReplaceWorkflowForDispatchRecovery.
        public byte[] ReplaceDeliveryDispatchForRecovery(IFiscalDocumentLease lease,
            byte[] expectedSnapshot, byte[] replacementSnapshot)
        {
            RequireInvoice(lease);
            if (expectedSnapshot == null || expectedSnapshot.Length == 0 ||
                replacementSnapshot == null || replacementSnapshot.Length == 0)
                throw new ArgumentException("Both workflow snapshots are required.");
            return database.Locked(lease,(held,tx) => {
                using (var command = SqlFiscalDatabase.Command(held.Connection,tx,
                    SqlStatements.ReplaceWorkflowForDispatchRecovery,
                    "@id",lease.Document.DocumentId,"@expected",expectedSnapshot,
                    "@expectedHash",SqlFiscalDatabase.Hash(expectedSnapshot),
                    "@payload",replacementSnapshot,"@hash",SqlFiscalDatabase.Hash(replacementSnapshot),
                    "@token",held.FencingToken)) command.ExecuteNonQuery();
                return replacementSnapshot;
            });
        }
        public Guid? PaymentChangeCandidate(IFiscalDocumentLease lease)
        {
            Guid? Review(SqlFiscalDatabase.Lease held, System.Data.SqlClient.SqlTransaction transaction)
            {
                return SqlProviderPaymentStore.ReviewPaymentChange(database, held, transaction, null, null);
            }

            return database.Locked<Guid?>(lease, Review);
        }

        public byte[] ChangePaymentMethod(IFiscalDocumentLease lease, byte[] expectedSnapshot,
            byte[] replacementSnapshot, int previousPaymentType, int paymentType)
        {
            return ChangePaymentMethod(lease, expectedSnapshot, replacementSnapshot, previousPaymentType, paymentType, null, null);
        }

        public byte[] ChangePaymentMethod(IFiscalDocumentLease lease, byte[] expectedSnapshot,
            byte[] replacementSnapshot, int previousPaymentType, int paymentType,
            Guid? confirmedAttemptId, string confirmedBy)
        {
            RequireInvoice(lease);
            if (previousPaymentType == paymentType)
                return expectedSnapshot;
            if (paymentType < 0 || paymentType > 4)
                throw new ArgumentOutOfRangeException(nameof(paymentType));
            if ((expectedSnapshot == null) != (replacementSnapshot == null))
                throw new ArgumentException("Both workflow snapshots must either be supplied or omitted.");
            return database.Locked(lease,(held,tx) => {
                if (confirmedAttemptId.HasValue)
                {
                    if (expectedSnapshot == null || string.IsNullOrWhiteSpace(confirmedBy))
                        throw new InvalidOperationException("Απαιτούνται αποθηκευμένο παραστατικό και επιβεβαίωση χειριστή.");
                    Guid? candidate = SqlProviderPaymentStore.ReviewPaymentChange(database, held, tx, confirmedAttemptId, confirmedBy);
                    if (candidate != confirmedAttemptId)
                        throw new InvalidOperationException("Τα στοιχεία της πληρωμής άλλαξαν. Ανανεώστε το παραστατικό.");
                }
                if (expectedSnapshot == null)
                {
                    using (var command = SqlFiscalDatabase.Command(held.Connection,tx,
                        SqlStatements.ChangePaymentWithoutWorkflow,
                        "@id",lease.Document.DocumentId,"@oldPayment",previousPaymentType,
                        "@newPayment",paymentType)) command.ExecuteNonQuery();
                    return null;
                }
                if (expectedSnapshot.Length == 0 || replacementSnapshot.Length == 0)
                    throw new ArgumentException("Workflow snapshots cannot be empty.");
                using (var command = SqlFiscalDatabase.Command(held.Connection,tx,
                    SqlStatements.ReplaceWorkflowForPaymentChange,
                    "@id",lease.Document.DocumentId,"@oldPayment",previousPaymentType,
                    "@newPayment",paymentType,"@expected",expectedSnapshot,
                    "@expectedHash",SqlFiscalDatabase.Hash(expectedSnapshot),
                    "@payload",replacementSnapshot,"@hash",SqlFiscalDatabase.Hash(replacementSnapshot),
                    "@now",DateTime.UtcNow,"@token",held.FencingToken)) command.ExecuteNonQuery();
                return replacementSnapshot;
            });
        }
        public int AllocateNumbers(IFiscalDocumentLease lease, DateTime? firstInvoiceDate = null)
        {
            RequireInvoice(lease);
            return database.Locked(lease, (held, tx) => {
                using (var command = SqlFiscalDatabase.Command(held.Connection, tx, SqlStatements.AllocateInvoiceNumbers,
                    "@id", lease.Document.DocumentId, "@firstDate", firstInvoiceDate ?? new DateTime(1753,1,1)))
                    return Convert.ToInt32(command.ExecuteScalar());
            });
        }
        public int AllocateIssueDateReissueIdentity(IFiscalDocumentLease lease,
            int previousNumber, string previousSeries, DateTime previousIssueDate,
            DateTime issueDate)
        {
            RequireInvoice(lease);
            if (previousNumber <= 0) throw new ArgumentOutOfRangeException(nameof(previousNumber));
            if (issueDate.Kind == DateTimeKind.Utc)
                throw new ArgumentException("The issue date must be local fiscal time.",nameof(issueDate));
            return database.Locked(lease,(held,tx) => {
                using (var command = SqlFiscalDatabase.Command(held.Connection,tx,
                    SqlStatements.AllocateIssueDateReissueIdentity,
                    "@id",lease.Document.DocumentId,"@oldNumber",previousNumber,
                    "@oldSeries",previousSeries ?? string.Empty,"@oldDate",previousIssueDate,
                    "@newDate",issueDate))
                    return Convert.ToInt32(command.ExecuteScalar());
            });
        }
        public byte[] ReplaceAfterIssueDateReissue(IFiscalDocumentLease lease,
            byte[] expectedSnapshot, byte[] replacementSnapshot,
            bool releaseSignedRequest = false)
        {
            RequireInvoice(lease);
            if (expectedSnapshot == null || expectedSnapshot.Length == 0 ||
                replacementSnapshot == null || replacementSnapshot.Length == 0)
                throw new ArgumentException("Both workflow snapshots are required.");
            return database.Locked(lease,(held,tx) => {
                var entries = database.Load(held, tx, nameof(FiscalJournalFamily.Submission));
                var submissions = entries.Select(entry => new FiscalAttemptEvidence(entry)).ToArray();
                var blocker = FindIssueDateReissueBlocker(lease.Document.DocumentId, submissions, releaseSignedRequest);
                if (blocker != null)
                    throw new InvalidOperationException("An unresolved fiscal attempt still blocks issue-date reissuance: " + blocker.Family + " / " + blocker.State + ".");
                using (var command = SqlFiscalDatabase.Command(held.Connection,tx,
                    SqlStatements.ReplaceWorkflowForIssueDateReissue,
                    "@id",lease.Document.DocumentId,"@expected",expectedSnapshot,
                    "@expectedHash",SqlFiscalDatabase.Hash(expectedSnapshot),
                    "@payload",replacementSnapshot,"@hash",SqlFiscalDatabase.Hash(replacementSnapshot),
                    "@token",held.FencingToken,
                    "@releaseSigned",releaseSignedRequest)) command.ExecuteNonQuery();
                return replacementSnapshot;
            });
        }

        public static FiscalAttemptEvidence FindIssueDateReissueBlocker(Guid invoiceId,
            FiscalAttemptEvidence[] entries, bool releaseSignedRequest)
        {
            var ordinaryBlocker = entries.FirstOrDefault(entry => entry.Family == nameof(FiscalJournalFamily.Submission)
                ? entry.State != "Rejected" && entry.State != "RetryAuthorized"
                : !(releaseSignedRequest && entry.Family == nameof(FiscalJournalFamily.Signing) && entry.State == "Signed"));
            if (ordinaryBlocker != null)
                return ordinaryBlocker;

            var authorized = entries.Where(entry => entry.Family == nameof(FiscalJournalFamily.Submission) && entry.State == "RetryAuthorized")
                .ToDictionary(entry => entry.AttemptId);
            if (authorized.Count == 0)
                return null;

            var resolved = new HashSet<Guid>();
            foreach (var rejected in entries.Where(entry => entry.Family == nameof(FiscalJournalFamily.Submission) && entry.State == "Rejected"))
            {
                var child = rejected;
                while (child.OriginalAttemptId.HasValue && authorized.TryGetValue(child.OriginalAttemptId.Value, out var original) &&
                    !resolved.Contains(original.AttemptId) && IsSameStableInvoiceRetry(original, child, invoiceId))
                {
                    resolved.Add(original.AttemptId);
                    child = original;
                }
            }
            return authorized.Values.FirstOrDefault(entry => !resolved.Contains(entry.AttemptId));
        }

        private static bool IsSameStableInvoiceRetry(FiscalAttemptEvidence original, FiscalAttemptEvidence child, Guid invoiceId)
        {
            if (original.Operation != "Issue" || child.Operation != original.Operation || child.Scope != original.Scope)
                return false;

            try
            {
                var source = JObject.Parse(original.SnapshotJson);
                var retry = JObject.Parse(child.SnapshotJson);
                var authorization = source["OperatorResendAuthorization"];
                Guid authorizedAttempt;
                var previousState = (string)authorization?["PreviousState"];
                if ((Guid?)source["InvoiceId"] != invoiceId || (Guid?)retry["InvoiceId"] != invoiceId ||
                    (int?)authorization?["Version"] != 1 ||
                    !Guid.TryParse((string)authorization?["PreviousAttemptId"], out authorizedAttempt) || authorizedAttempt != original.AttemptId ||
                    (previousState != "Unknown" && previousState != "Sending"))
                    return false;

                var originalContext = JObject.Parse((string)source["RoutingContext"] ?? "{}");
                var retryContext = JObject.Parse((string)retry["RoutingContext"] ?? "{}");
                var providerKey = (string)originalContext["Route"]?["ProviderKey"];
                if (string.IsNullOrWhiteSpace(providerKey) ||
                    !original.Scope.StartsWith(providerKey + "|", StringComparison.Ordinal) ||
                    !(originalContext["Identity"] is JObject) || !JToken.DeepEquals(originalContext, retryContext))
                    return false;

                // iTimologia also carries the stable InvoiceId on the wire.
                // For destinations keyed by the fiscal payload, require exactly the same request.
                if (providerKey == InvoiceProviderCatalog.ITimologiaKey)
                    return true;
                return (providerKey == InvoiceProviderCatalog.DirectIlydaKey || providerKey == InvoiceProviderCatalog.MyDataKey) &&
                    !string.IsNullOrWhiteSpace(original.RequestSha256) && original.RequestSha256 == child.RequestSha256;
            }
            catch (Exception exception) when (exception is JsonException || exception is ArgumentException || exception is InvalidCastException || exception is FormatException)
            {
                return false;
            }
        }
        private static void RequireInvoice(IFiscalDocumentLease lease)
        {
            if (lease == null || lease.Document.Kind != FiscalDocumentKind.Invoice) throw new ArgumentException("Invoice lease required.");
        }
    }
}
