using System;

using System.Linq;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Exedron.Invoicing.Core
{
    // HTTP evidence only: fiscal recovery and retry authorization remain in the existing workflow.
    public sealed class ITimologiaSubmissionAttempt : IRoutedSubmission
    {
        public static bool IsExternalIdTaken(int? statusCode, string response)
        {
            if (statusCode != 422 || string.IsNullOrWhiteSpace(response))
            {
                return false;
            }
            if (IsExternalIdMessage(response))
            {
                return true;
            }
            try
            {
                byte[] json = Encoding.UTF8.GetBytes(response);
                using (var reader = JsonReaderWriterFactory.CreateJsonReader(json, XmlDictionaryReaderQuotas.Max))
                {
                    var root = XElement.Load(reader);
                    foreach (var value in root.DescendantsAndSelf().Where(element => (string)element.Attribute("type") == "string"))
                    {
                        var path = value.AncestorsAndSelf();
                        bool inError = path.Any(element => element.Parent == root &&
                            (element.Name == "error" || element.Name == "message" || element.Name == "errors" || element.Name == "description"));
                        if (!inError && value != root && (string)root.Attribute("type") != "array")
                        {
                            continue;
                        }
                        if (IsExternalIdMessage(value.Value))
                        {
                            return true;
                        }
                        bool externalIdField = path.Any(element => element.Name == "ext_system_id");
                        string message = value.Value.Trim().TrimEnd('.');
                        if (externalIdField && string.Equals(message, "has already been taken", StringComparison.OrdinalIgnoreCase))
                        {
                            return true;
                        }
                    }
                    return false;
                }
            }
            catch (XmlException)
            {
                return false;
            }
        }

        private static bool IsExternalIdMessage(string value)
        {
            string message = value.Trim().TrimEnd('.').Replace('_', ' ');
            return string.Equals(message, "The ext system id has already been taken", StringComparison.OrdinalIgnoreCase);
        }

        public string RoutingContext { get; set; }
        public Guid AttemptId { get; set; }
        public Guid InvoiceId { get; set; }
        public bool TestMode { get; set; }
        public string IssuerVat { get; set; }
        public string Endpoint { get; set; }
        public string RequestJson { get; set; }
        public int? StatusCode { get; set; }
        public string ResponseJson { get; set; }
        public string PrintMetadataResponseJson { get; set; }
        public string ReconciliationUid { get; set; }
        public string ReconciliationMark { get; set; }
        // Keep the original wrapped 228 even when subsequent lookups fail or return a normalized invoice.
        public string DuplicateResponseJson { get; set; }

        // Historical accepted snapshots are compared field by field during print enrichment.
        public bool ShouldSerializeDuplicateResponseJson()
        {
            return DuplicateResponseJson != null;
        }

        public string TransportError { get; set; }
        public string State { get; set; }
        public DateTime CreatedUtc { get; set; }
        public DateTime? CompletedUtc { get; set; }
    }

    public interface IITimologiaSubmissionStore
    {
        IDisposable Acquire(Guid invoiceId);
        // Isolate the lookup by environment and issuer; an unknown result never authorizes a resend.
        ITimologiaSubmissionAttempt LoadLatest(Guid invoiceId, bool testMode, string issuerVat);
        void Begin(ITimologiaSubmissionAttempt attempt);
        void Complete(ITimologiaSubmissionAttempt attempt);
    }
}
