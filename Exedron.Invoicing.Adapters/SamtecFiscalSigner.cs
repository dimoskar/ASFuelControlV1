using System;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Xml.Linq;
using Exedron.Invoicing.Core;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Exedron.Invoicing.Adapters.Samtec
{
    public sealed class SamtecFuelQuantityAdjustment
    {
        public decimal OriginalQuantity { get; private set; }
        public decimal ProposedQuantity { get; private set; }
        public decimal ItemAmount { get; private set; }
        public decimal CalculatedGross { get; private set; }
        public decimal GrossAmount { get; private set; }

        public static SamtecFuelQuantityAdjustment Calculate(decimal quantity, decimal price, decimal signedGross)
        {
            decimal gross = Math.Abs(signedGross);
            if (price <= 0 || quantity <= 0 || price != decimal.Round(gross / quantity, 5))
            {
                return null;
            }
            decimal product = decimal.Round(quantity * price, 2);
            if (product == gross)
            {
                return null;
            }
            // Start at the nearest edge of the cent's rounding interval. Check
            // its neighbour too because midpoint-to-even can exclude the edge.
            bool increase = product < gross;
            decimal edge = (increase ? gross - 0.005m : gross + 0.005m) * 1000m / price;
            decimal millilitres = increase ? decimal.Ceiling(edge) : decimal.Floor(edge);
            decimal proposed = millilitres / 1000m;
            if (decimal.Round(proposed * price, 2) != gross)
            {
                proposed += increase ? 0.001m : -0.001m;
            }
            if (proposed <= 0 || decimal.Round(proposed * price, 2) != gross)
            {
                return null;
            }
            return new SamtecFuelQuantityAdjustment
            {
                OriginalQuantity = quantity, ProposedQuantity = proposed, ItemAmount = price,
                CalculatedGross = product, GrossAmount = gross
            };
        }

        public string ConfirmationText()
        {
            return string.Format(CultureInfo.CurrentCulture,
                "Ποσότητα στο αίτημα Samtec: {0:F3} L × {1:F5} €/L = {2:F2} €.\r\n" +
                "Προτεινόμενη ποσότητα: {3:F3} L × {1:F5} €/L = {4:F2} €.\r\n\r\n" +
                "Να χρησιμοποιηθεί η προτεινόμενη ποσότητα μόνο για τη σήμανση του ίδιου παραστατικού;",
                OriginalQuantity, ItemAmount, CalculatedGross, ProposedQuantity, GrossAmount);
        }
    }

    // DeviceId identifies an immutable, versioned configuration profile. The host must
    // retain old profiles for historical requests, rather than resolve through current settings.
    public sealed class SamtecDeviceProfile
    {
        [JsonConstructor]
        public SamtecDeviceProfile(FiscalSigningScope scope, Uri endpoint, string eftPosTID = null)
        {
            if (scope == null || scope.SignerKey != SamtecFiscalSigner.Key) throw new ArgumentException("A Samtec scope is required.");
            if (endpoint == null || !endpoint.IsAbsoluteUri || (endpoint.Scheme != "http" && endpoint.Scheme != "https") ||
                endpoint.UserInfo.Length != 0 || endpoint.Query.Length != 0 || endpoint.Fragment.Length != 0)
                throw new ArgumentException("An explicit HTTP(S) device endpoint without credentials, query or fragment is required.");
            Scope = scope; Endpoint = endpoint;
            EftPosTID = string.IsNullOrWhiteSpace(eftPosTID) ? null : eftPosTID.Trim();
        }
        public FiscalSigningScope Scope { get; }
        public Uri Endpoint { get; }
        // Samtec performs the card/IRIS transaction as part of the same Sign
        // request. Keep the terminal with the immutable device profile so a
        // prepared request never switches terminal after configuration changes.
        public string EftPosTID { get; }
    }

    // GetLastInvoiceInfo is the documented read-only recovery command. It binds
    // the response to the immutable InvoiceUID before any recovered signature is
    // accepted. Transport-unknown requests still retain their exact persisted bytes.
    public sealed class SamtecFiscalSigner : IFiscalSigner, IFiscalSigningRequestValidator,
        IFiscalSignerRecovery, IFiscalSignerRecoveryPolicy,
        IFiscalSignerRecordedResponseRecovery, IFiscalSignerAutomaticRetryPolicy,
        IFiscalSignerDeferredRetryPolicy, IDisposable
    {
        public const string Key = "Samtec";
        public const string Format = "samtec-sign-json/v1";
        public const string FuelSummaryFormat = "samtec-fuel-summary/v1";
        private const string RetryableDiagnostic = "SAMTEC_RETRYABLE: ";
        public const string OperatorReconciliationDiagnostic =
            "Operator evidence confirms Samtec did not sign and POS did not charge.";
        public const string ConfirmedUnsignedDiagnostic = "Operator verified with Samtec that the invoice was not signed.";
        private const string RecordedXmlParsingDiagnostic =
            "The recorded device response remains unconfirmed: JsonReaderException";
        private readonly SamtecDeviceProfile profile;
        private readonly HttpClient client;
        public SamtecFiscalSigner(SamtecDeviceProfile profile, HttpMessageHandler transport = null)
        {
            this.profile = profile ?? throw new ArgumentNullException(nameof(profile));
            client = transport == null
                ? new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
                : new HttpClient(transport, false);
            client.Timeout = TimeSpan.FromSeconds(130);
        }
        public FiscalSignerCapabilities Capabilities { get; } = new FiscalSignerCapabilities(Key,
            new[] { FiscalDocumentKind.Invoice, FiscalDocumentKind.Balance, FiscalDocumentKind.TankFilling });
        public int MaximumAutomaticDispatches => 3;
        public bool CanRetry(FiscalSigningRequest originalRequest, FiscalSigningResult result)
        {
            return originalRequest != null && result != null && result.AttemptId == originalRequest.AttemptId &&
                result.State == FiscalSigningState.Unknown &&
                ((result.Diagnostic ?? "").StartsWith(RetryableDiagnostic,StringComparison.Ordinal) ||
                 LegacyRetryableDiagnostic(result.Diagnostic));
        }
        public TimeSpan DeferredRetryDelay => TimeSpan.FromMinutes(5);
        public bool CanRecover(FiscalSigningRequest originalRequest,
            FiscalSigningResult recordedResult)
        {
            return originalRequest != null && recordedResult != null &&
                recordedResult.AttemptId == originalRequest.AttemptId &&
                IsMatchingWrongJsonInvoiceUid(originalRequest,
                    recordedResult.Response);
        }
        public bool CanRetryAfterDelay(FiscalSigningRequest originalRequest,
            FiscalSigningResult result)
        {
            return originalRequest != null && result != null &&
                result.AttemptId == originalRequest.AttemptId &&
                result.State == FiscalSigningState.Unknown &&
                (result.Diagnostic ?? "").StartsWith(
                    "Automatic signing retries were exhausted",StringComparison.Ordinal);
        }
        private static bool LegacyRetryableDiagnostic(string diagnostic)
        {
            string value = diagnostic ?? "";
            if (value.StartsWith("Signing was interrupted",StringComparison.Ordinal) ||
                value.StartsWith("The signing call did not return a confirmed outcome: HttpRequestException",StringComparison.Ordinal) ||
                value.StartsWith("The signing call did not return a confirmed outcome: TaskCanceledException",StringComparison.Ordinal) ||
                value.StartsWith("Unconfirmed device response: HttpRequestException",StringComparison.Ordinal) ||
                value.StartsWith("Unconfirmed device response: TaskCanceledException",StringComparison.Ordinal) ||
                value.StartsWith("Unconfirmed device response: OperationCanceledException",StringComparison.Ordinal))
                return true;
            const string statusPrefix = "Device HTTP status ";
            if (!value.StartsWith(statusPrefix,StringComparison.Ordinal)) return false;
            int end = value.IndexOf(';',statusPrefix.Length), status;
            return end > statusPrefix.Length && int.TryParse(value.Substring(statusPrefix.Length,
                end - statusPrefix.Length),out status) &&
                (status == 404 || status == 408 || status == 429 || status >= 500);
        }

        public static FiscalSigningRequest Prepare(FiscalDocumentReference document, FiscalSigningScope scope, Request wire)
        {
            return Prepare(document, scope, wire, Format);
        }

        public static FiscalSigningRequest Prepare(FiscalDocumentReference document, FiscalSigningScope scope, Request wire, string format)
        {
            if (wire == null) throw new ArgumentNullException(nameof(wire));
            var attempt = Guid.NewGuid();
            string json = JsonConvert.SerializeObject(wire);
            byte[] payload = Encoding.UTF8.GetBytes(json);
            var request = new FiscalSigningRequest(attempt, document, scope, format, payload);
            ValidatePayload(request);
            return request;
        }
        public void Validate(FiscalSigningRequest request)
        {
            if (request == null || !FiscalSigningCoordinator.SameScope(request.Scope, profile.Scope))
                throw new InvalidOperationException("The configured device does not match the historical signing scope.");
            ValidatePayload(request);
            var wire = Deserialize(request);
            var pos = wire.Doc.Payments == null ? null : wire.Doc.Payments.SingleOrDefault(p => p.Type == 1);
            if (pos != null && !string.Equals(pos.EftposTID as string, profile.EftPosTID, StringComparison.Ordinal))
                throw new InvalidOperationException("The Samtec EFTPOS terminal differs from the saved device profile.");
        }
        private static Request Deserialize(FiscalSigningRequest request) =>
            JsonConvert.DeserializeObject<Request>(new UTF8Encoding(false, true).GetString(request.Payload),
                new JsonSerializerSettings { MissingMemberHandling = MissingMemberHandling.Error });
        private static void ValidatePayload(FiscalSigningRequest request)
        {
            if ((request.PayloadFormat != Format && request.PayloadFormat != FuelSummaryFormat) || request.Scope.SignerKey != Key)
                throw new InvalidOperationException("Unsupported Samtec payload format or signer.");
            // Reject unmodelled fields (including hidden device commands) before transport.
            var wire = Deserialize(request);
            var details = wire?.Doc?.InvoiceDetails;
            Guid uid;
            if (details == null || wire.JobType != "Sign" || wire.JobParams != null ||
                !Guid.TryParse(details.InvoiceUID, out uid) || uid != request.Document.DocumentId ||
                details.PrintDevice != 0 || details.ReqForToken != 0 || string.IsNullOrWhiteSpace(wire.AtxtContent))
                throw new InvalidOperationException("A rendered, matching sign-only document is required.");
            if (details.InvoiceType == 215 || details.CancelInvNo != null || details.CancelInvSeries != null ||
                (details.CancelInvType ?? 0) != 0 || (details.CancelDevDailyNum ?? 0) != 0)
                throw new InvalidOperationException("Cancellation requires verified parent device evidence and the cancellation workflow.");
            if (wire.Doc.Payments != null && wire.Doc.Payments.Any(p => p == null || p.EftposTransType != 0 ||
                (p.Type == 1 ? !(p.EftposTID is string) || string.IsNullOrWhiteSpace((string)p.EftposTID) :
                (p.Type != 0 && p.Type != 5) || p.EftposTID != null)))
                throw new InvalidOperationException("Invalid Samtec payment or EFTPOS fields.");
            switch (request.Document.Kind)
            {
                case FiscalDocumentKind.Invoice:
                    if (details.InvoiceType <= 0 || string.IsNullOrWhiteSpace(details.InvoiceNo) ||
                        wire.InputType != SamtecRequestBuilder.InputType(details.InvoiceType) ||
                        (wire.InputType == 1 && (wire.Doc.TransactionLines == null || wire.Doc.TransactionLines.Length == 0 ||
                            wire.Doc.Payments == null || wire.Doc.Payments.Length != 1)))
                        throw new InvalidOperationException("An issued invoice with matching lines and payment is required.");
                    foreach (var line in wire.Doc.TransactionLines ?? new Transactionline[0])
                    {
                        decimal gross = Math.Abs(line.GrossAmount);
                        decimal product = decimal.Round(line.ItemAmount * line.SaleQty,2,
                            MidpointRounding.ToEven);
                        if (line.ItemAmount <= 0 || line.SaleQty <= 0 || line.NetAmount < 0 ||
                            line.VatAmount < 0 || gross <= 0 ||
                            decimal.Round(line.NetAmount + line.VatAmount,2) != gross ||
                            (product != gross && !(request.PayloadFormat == FuelSummaryFormat && wire.Doc.TransactionLines.Length == 1 && line.FuelCode > 0 &&
                                line.MeasurementUnit == 3 && line.ItemAmount == decimal.Round(gross / line.SaleQty, 5))))
                            throw new InvalidOperationException(
                                "A Samtec transaction line must use a VAT-inclusive ItemAmount consistent with its gross total.");
                    }
                    break;
                case FiscalDocumentKind.Balance:
                case FiscalDocumentKind.TankFilling:
                    if (wire.InputType != 2 || details.InvoiceTotal != 0 || wire.Doc.Payments != null || wire.Doc.TransactionLines != null ||
                        (request.Document.Kind == FiscalDocumentKind.Balance ? details.InvoiceType != 501 : details.InvoiceType != 40 && details.InvoiceType != 181))
                        throw new InvalidOperationException("Invalid non-invoice signing document.");
                    break;
                default: throw new NotSupportedException("This document kind has no implemented Samtec signing operation.");
            }
        }
        public FiscalSigningResult Sign(FiscalSigningRequest request)
        {
            Validate(request);
            string raw = null;
            try
            {
                using (var message = new HttpRequestMessage(HttpMethod.Post, profile.Endpoint))
                {
                    message.Content = new ByteArrayContent(request.Payload);
                    message.Content.Headers.ContentType = new MediaTypeHeaderValue("text/json");
                    message.Headers.TryAddWithoutValidation("charset", "UTF-8");
                    message.Headers.TryAddWithoutValidation("Accept", "application/json, text/javascript, */*");
                    using (var response = client.SendAsync(message).GetAwaiter().GetResult())
                    {
                        raw = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                        if (!response.IsSuccessStatusCode)
                        {
                            int status = (int)response.StatusCode;
                            string diagnostic = "Device HTTP status " + status + "; signing outcome is unconfirmed.";
                            if (status == 404 || status == 408 || status == 429 || status >= 500)
                                diagnostic = RetryableDiagnostic + diagnostic;
                            return FiscalSigningResult.Unknown(request.AttemptId, raw, diagnostic);
                        }
                        FiscalSigningResult parsed = Parse(request, raw);
                        bool checkLastInvoice = ShouldCheckLastInvoice(request,
                            raw);
                        if (checkLastInvoice)
                        {
                            FiscalSigningResult recovered = Recover(request);
                            if (recovered.State == FiscalSigningState.Signed)
                            {
                                return recovered;
                            }
                        }
                        return parsed;
                    }
                }
            }
            catch (Exception ex)
            {
                string diagnostic = "Unconfirmed device response: " + ex.GetType().Name;
                // Once response text was received, a parser/contract failure is
                // not a transport retry. Preserve it for operator reconciliation.
                if (raw == null) diagnostic = RetryableDiagnostic + diagnostic;
                return FiscalSigningResult.Unknown(request.AttemptId, raw,diagnostic);
            }
        }
        public FiscalSigningResult Recover(FiscalSigningRequest request)
        {
            Validate(request);
            string raw = null;
            try
            {
                var lookup = new
                {
                    JobType = "GetLastInvoiceInfo",
                    JobParams = request.Document.DocumentId.ToString()
                };
                string lookupJson = JsonConvert.SerializeObject(lookup);
                byte[] lookupBytes = new UTF8Encoding(false).GetBytes(lookupJson);
                using (var message = new HttpRequestMessage(HttpMethod.Post,
                    profile.Endpoint))
                {
                    message.Content = new ByteArrayContent(lookupBytes);
                    message.Content.Headers.ContentType =
                        new MediaTypeHeaderValue("text/json");
                    message.Headers.TryAddWithoutValidation("charset", "UTF-8");
                    message.Headers.TryAddWithoutValidation("Accept",
                        "application/json, text/javascript, */*");
                    var responseTask = client.SendAsync(message);
                    using (var response = responseTask.GetAwaiter().GetResult())
                    {
                        var bodyTask = response.Content.ReadAsStringAsync();
                        raw = bodyTask.GetAwaiter().GetResult();
                        if (!response.IsSuccessStatusCode)
                        {
                            int status = (int)response.StatusCode;
                            return FiscalSigningResult.Unknown(request.AttemptId,
                                raw, "GetLastInvoiceInfo HTTP status " + status +
                                "; signing recovery remains unconfirmed.");
                        }
                        return ParseLastInvoice(request, raw);
                    }
                }
            }
            catch (Exception ex)
            {
                return FiscalSigningResult.Unknown(request.AttemptId, raw,
                    "GetLastInvoiceInfo did not confirm the signing outcome: " +
                    ex.GetType().Name);
            }
        }
        public FiscalSigningResult RecoverRecorded(FiscalSigningRequest request, string recordedResponse,
            string recordedDiagnostic)
        {
            Validate(request);
            if (string.IsNullOrWhiteSpace(recordedResponse))
                return FiscalSigningResult.Unknown(request.AttemptId, recordedResponse,
                    "The recorded device response is empty.");
            if ((recordedDiagnostic ?? "").StartsWith(RetryableDiagnostic,StringComparison.Ordinal) ||
                (recordedDiagnostic ?? "").StartsWith("Automatic signing retries were exhausted",StringComparison.Ordinal))
                return FiscalSigningResult.Unknown(request.AttemptId,recordedResponse,recordedDiagnostic);
            try
            {
                if (recordedDiagnostic == OperatorReconciliationDiagnostic || recordedDiagnostic == ConfirmedUnsignedDiagnostic ||
                    recordedDiagnostic == RecordedXmlParsingDiagnostic)
                {
                    bool reconciled = MatchesRecordedOperatorReconciliation(request, recordedResponse);
                    if (reconciled)
                    {
                        string diagnostic = recordedDiagnostic == ConfirmedUnsignedDiagnostic ? ConfirmedUnsignedDiagnostic : OperatorReconciliationDiagnostic;
                        return FiscalSigningResult.Rejected(request.AttemptId, recordedResponse, diagnostic);
                    }
                }

                return Parse(request, recordedResponse);
            }
            catch (Exception ex)
            {
                return FiscalSigningResult.Unknown(request.AttemptId, recordedResponse,
                    "The recorded device response remains unconfirmed: " + ex.GetType().Name);
            }
        }

        public static FiscalSigningResult RecordConfirmedUnsigned(FiscalSigningRequest request, string operatorName, string reference)
        {
            if (string.IsNullOrWhiteSpace(operatorName) || string.IsNullOrWhiteSpace(reference))
            {
                throw new ArgumentException("Enter the operator and the source of the confirmation.");
            }
            ValidatePayload(request);
            var wire = Deserialize(request);
            var cardPayments = (wire.Doc.Payments ?? new Payment[0]).Where(IsCardPayment).ToArray();
            var evidence = new XElement("ManualSamtecReconciliation");
            evidence.SetAttributeValue("InvoiceUID", request.Document.DocumentId);
            evidence.SetAttributeValue("AttemptId", request.AttemptId);
            evidence.SetAttributeValue("RequestSha256", request.PayloadSha256);
            evidence.SetAttributeValue("RecordedBy", operatorName);
            var samtec = new XElement("Samtec");
            samtec.SetAttributeValue("Result", "NotSigned");
            samtec.SetElementValue("Reference", reference);
            evidence.Add(samtec);
            foreach (var payment in cardPayments)
            {
                var pos = new XElement("POS");
                pos.SetElementValue("Reference", reference);
                pos.SetAttributeValue("TerminalId", payment.EftposTID);
                pos.SetAttributeValue("AmountEUR", payment.Value);
                pos.SetAttributeValue("Result", "NoCharge");
                evidence.Add(pos);
            }
            var response = evidence.ToString(SaveOptions.DisableFormatting);
            var diagnostic = cardPayments.Length == 0 ? ConfirmedUnsignedDiagnostic : OperatorReconciliationDiagnostic;
            return FiscalSigningResult.Rejected(request.AttemptId, response, diagnostic);
        }

        private static bool IsCardPayment(Payment payment)
        {
            return payment.Type == 1;
        }

        private static bool MatchesRecordedOperatorReconciliation(FiscalSigningRequest request, string recordedResponse)
        {
            // This audit record is only recognized during local recovery. A live
            // Samtec reply still goes through the device JSON parser.
            if (!recordedResponse.StartsWith("<ManualSamtecReconciliation ", StringComparison.Ordinal))
            {
                return false;
            }

            var evidence = XElement.Parse(recordedResponse);
            string recordedInvoiceUid = (string)evidence.Attribute("InvoiceUID");
            string recordedAttemptId = (string)evidence.Attribute("AttemptId");
            string recordedRequestHash = (string)evidence.Attribute("RequestSha256");
            string recordedBy = (string)evidence.Attribute("RecordedBy");
            Guid invoiceUid;
            Guid attemptId;
            if (evidence.Name != "ManualSamtecReconciliation" ||
                !Guid.TryParse(recordedInvoiceUid, out invoiceUid) ||
                invoiceUid != request.Document.DocumentId ||
                !Guid.TryParse(recordedAttemptId, out attemptId) ||
                attemptId != request.AttemptId ||
                !string.Equals(recordedRequestHash, request.PayloadSha256, StringComparison.OrdinalIgnoreCase) ||
                string.IsNullOrWhiteSpace(recordedBy))
            {
                return false;
            }

            var samtec = evidence.Element("Samtec");
            string samtecReference = (string)samtec?.Element("Reference");
            if ((string)samtec?.Attribute("Result") != "NotSigned" ||
                string.IsNullOrWhiteSpace(samtecReference))
            {
                return false;
            }

            var wire = Deserialize(request);
            var cards = (wire.Doc.Payments ?? new Payment[0]).Where(IsCardPayment).ToArray();
            var terminals = evidence.Elements("POS").ToArray();
            if (cards.Length != terminals.Length) return false;
            for (int i = 0; i < cards.Length; i++)
            {
                var pos = terminals[i];
                string terminalId = (string)pos.Attribute("TerminalId");
                string recordedAmount = (string)pos.Attribute("AmountEUR");
                string posReference = (string)pos.Element("Reference");
                decimal amount;
                if ((string)pos.Attribute("Result") != "NoCharge" || string.IsNullOrWhiteSpace(posReference) ||
                    !string.Equals(terminalId, cards[i].EftposTID as string, StringComparison.Ordinal) ||
                    !decimal.TryParse(recordedAmount, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out amount) ||
                    amount != cards[i].Value) return false;
            }
            return true;
        }

        public static SamtecFuelQuantityAdjustment ReviewFuelQuantity(FiscalSigningRequest request)
        {
            if (request == null || request.PayloadFormat != FuelSummaryFormat || request.Scope.SignerKey != Key)
            {
                return null;
            }
            var wire = Deserialize(request);
            var lines = wire.Doc?.TransactionLines;
            if (wire.InputType != 1 || lines == null || lines.Length != 1 || lines[0].FuelCode <= 0 || lines[0].MeasurementUnit != 3)
            {
                return null;
            }
            var line = lines[0];
            return SamtecFuelQuantityAdjustment.Calculate(line.SaleQty, line.ItemAmount, line.GrossAmount);
        }

        public static FiscalSigningRequest ApplyReviewedFuelQuantity(FiscalSigningRequest request, decimal reviewedQuantity)
        {
            var adjustment = ReviewFuelQuantity(request);
            if (adjustment == null || adjustment.ProposedQuantity != reviewedQuantity)
            {
                throw new InvalidOperationException("Η προτεινόμενη ποσότητα σήμανσης άλλαξε. Ελέγξτε ξανά το αίτημα.");
            }
            var wire = Deserialize(request);
            wire.Doc.TransactionLines[0].SaleQty = reviewedQuantity;
            return Prepare(request.Document, request.Scope, wire, FuelSummaryFormat);
        }

        // A definitive rejection permits a new attempt. Reconcile an immutable
        // request by folding its final gross amount into the VAT-inclusive item
        // amount while preserving the saved physical quantity.
        public static FiscalSigningRequest CorrectLineAmountsForRetry(FiscalSigningRequest rejected)
        {
            if (rejected == null || (rejected.PayloadFormat != Format && rejected.PayloadFormat != FuelSummaryFormat) || rejected.Scope.SignerKey != Key)
                throw new ArgumentException("A saved Samtec signing request is required.");
            var wire = Deserialize(rejected);
            if (rejected.PayloadFormat == FuelSummaryFormat)
            {
                return Prepare(rejected.Document, rejected.Scope, wire, FuelSummaryFormat);
            }
            foreach (var line in wire.Doc?.TransactionLines ?? new Transactionline[0])
            {
                decimal gross = Math.Abs(line.GrossAmount);
                line.ItemAmount = EffectiveVatInclusiveItemAmount(gross,line.SaleQty);
            }
            return Prepare(rejected.Document, rejected.Scope, wire);
        }
        public static decimal EffectiveVatInclusiveItemAmount(decimal grossAmount,
            decimal saleQuantity)
        {
            grossAmount = Math.Abs(grossAmount);
            saleQuantity = Math.Abs(saleQuantity);
            if (grossAmount <= 0 || saleQuantity <= 0)
                throw new InvalidOperationException(
                    "A positive Samtec gross amount and quantity are required.");
            decimal exact = grossAmount / saleQuantity;
            // The Samtec template restricts fuel quantity to three decimals but
            // does not impose the same limit on ItemAmount. Five decimals retain
            // the effective VAT-inclusive unit price used by existing invoice data.
            decimal result = decimal.Round(exact,5,MidpointRounding.ToEven);
            if (decimal.Round(result * saleQuantity,2,MidpointRounding.ToEven) != grossAmount)
                throw new InvalidOperationException(
                    "The discounted Samtec item amount cannot represent the saved line total.");
            return result;
        }
        private static FiscalSigningResult Parse(FiscalSigningRequest request, string raw)
        {
            var response = JObject.Parse(raw);
            string uid = (string)response["InvoiceUID"], job = (string)response["JobType"], code = (string)response["ResultCode"];
            Guid parsed;
            if ((uid != null && (!Guid.TryParse(uid, out parsed) || parsed != request.Document.DocumentId)) ||
                (job != null && job != "Sign"))
                return FiscalSigningResult.Unknown(request.AttemptId, raw, "Device response belongs to a different document or operation.");
            bool attributed = job == "Sign" && Guid.TryParse(uid, out parsed) && parsed == request.Document.DocumentId;
            if (attributed && IsDuplicateInvoiceUid(code))
            {
                string signature = FirstText(response,"Signature","FiscalSignature","Sign");
                if (ValidSignature(signature))
                    return FiscalSigningResult.Signed(request.AttemptId,signature,
                        FirstText(response,"QrCode","QRCode","QrCodeUrl"),uid,raw);
                return FiscalSigningResult.Unknown(request.AttemptId,raw,
                    "The device reports a duplicate InvoiceUID, which is evidence that the original request was signed, " +
                    "but the original signature was not returned. Automatic retries stopped; operator recovery is required.");
            }
            if (attributed && IsTransientRejection(code))
                return FiscalSigningResult.Unknown(request.AttemptId,raw,
                    RetryableDiagnostic + "The device temporarily rejected the matching request: " +
                    (code ?? "unknown response"));
            if (attributed && !string.IsNullOrWhiteSpace(code) &&
                (code.StartsWith("Error", StringComparison.OrdinalIgnoreCase) ||
                 code.IndexOf("ReplyCodeError", StringComparison.OrdinalIgnoreCase) >= 0))
                return FiscalSigningResult.Rejected(request.AttemptId, raw,
                    "The device explicitly rejected the matching signing request: " + code.Split(',')[0].Trim());
            var parts = (code ?? "").Split(',');
            if (parts.Length < 2 || parts[0].Trim() != "ΔΦΣΣ" || string.IsNullOrWhiteSpace(parts[1]) ||
                parts[1].Trim() == "-" || parts[1].Trim() == "Sign Device A" || code.IndexOf("Error", StringComparison.OrdinalIgnoreCase) >= 0)
                return FiscalSigningResult.Unknown(request.AttemptId, raw, "Device reply contains no confirmed fiscal signature.");
            string qr = null; Uri uri;
            if (parts.Length > 2 && Uri.TryCreate(parts[2].Trim(), UriKind.Absolute, out uri) && uri.Scheme == "https") qr = parts[2].Trim();
            return FiscalSigningResult.Signed(request.AttemptId, parts[1].Trim(), qr, uid, raw);
        }
        private static bool ShouldCheckLastInvoice(FiscalSigningRequest request,
            string raw)
        {
            return IsMatchingWrongJsonInvoiceUid(request, raw);
        }
        private static bool IsMatchingWrongJsonInvoiceUid(
            FiscalSigningRequest request, string raw)
        {
            if (request == null || string.IsNullOrWhiteSpace(raw))
            {
                return false;
            }
            try
            {
                var response = JObject.Parse(raw);
                string job = (string)response["JobType"];
                string uid = (string)response["InvoiceUID"];
                string code = (string)response["ResultCode"];
                Guid parsedUid;
                return string.Equals(job, "Sign", StringComparison.Ordinal) &&
                    Guid.TryParse(uid, out parsedUid) &&
                    parsedUid == request.Document.DocumentId &&
                    !string.IsNullOrWhiteSpace(code) &&
                    code.IndexOf("Wrong JSON Invoice UID",
                        StringComparison.OrdinalIgnoreCase) >= 0 &&
                    code.IndexOf("93/D0/02",
                        StringComparison.OrdinalIgnoreCase) >= 0;
            }
            catch (JsonException)
            {
                return false;
            }
        }
        private static FiscalSigningResult ParseLastInvoice(
            FiscalSigningRequest request, string raw)
        {
            var response = JObject.Parse(raw);
            string job = (string)response["JobType"];
            string uid = (string)response["InvoiceUID"];
            string code = (string)response["ResultCode"];
            Guid parsedUid;
            bool matchingResponse = string.Equals(job, "GetLastInvoiceInfo",
                    StringComparison.Ordinal) &&
                Guid.TryParse(uid, out parsedUid) &&
                parsedUid == request.Document.DocumentId;
            if (!matchingResponse)
            {
                return FiscalSigningResult.Unknown(request.AttemptId, raw,
                    "GetLastInvoiceInfo did not return the requested InvoiceUID.");
            }
            var parts = (code ?? string.Empty).Split(',');
            string signature = FirstText(response, "Signature",
                "FiscalSignature", "Sign");
            if (!ValidSignature(signature) && parts.Length > 1)
            {
                signature = parts[1].Trim();
            }
            if (!ValidSignature(signature) ||
                (code ?? string.Empty).StartsWith("Error",
                    StringComparison.OrdinalIgnoreCase))
            {
                return FiscalSigningResult.Unknown(request.AttemptId, raw,
                    "GetLastInvoiceInfo found no confirmed signature for the " +
                    "requested InvoiceUID.");
            }
            string qrCode = FirstText(response, "QrCode", "QRCode",
                "QrCodeUrl");
            Uri qrUri;
            if (string.IsNullOrWhiteSpace(qrCode) && parts.Length > 2 &&
                Uri.TryCreate(parts[2].Trim(), UriKind.Absolute, out qrUri) &&
                (qrUri.Scheme == Uri.UriSchemeHttp ||
                 qrUri.Scheme == Uri.UriSchemeHttps))
            {
                qrCode = parts[2].Trim();
            }
            return FiscalSigningResult.Signed(request.AttemptId, signature,
                qrCode, uid, raw);
        }
        private static bool IsTransientRejection(string code)
        {
            if (string.IsNullOrWhiteSpace(code)) return false;
            string value = code.ToLowerInvariant();
            return value.Contains("17/f0/02") || value.Contains("χρήση μενού") ||
                value.Contains("χρηση μενου") || value.Contains("device busy") ||
                value.Contains("temporar") || value.Contains("try again") ||
                value.Contains("προσωριν") || value.Contains("απασχολ");
        }
        private static bool IsDuplicateInvoiceUid(string code)
        {
            if (string.IsNullOrWhiteSpace(code)) return false;
            string value = code.ToLowerInvariant();
            bool duplicate = value.Contains("duplicate") || value.Contains("already exists") ||
                value.Contains("already signed") || value.Contains("already been signed") ||
                value.Contains("ήδη υπάρχει") || value.Contains("ηδη υπαρχει") ||
                value.Contains("ήδη υπογραφ") || value.Contains("ηδη υπογραφ");
            return duplicate && (value.Contains("invoiceuid") || value.Contains("invoice uid") ||
                value.Contains("invoice id") || value.Contains("παραστατικ"));
        }
        private static string FirstText(JObject response, params string[] names)
        {
            foreach (string name in names)
            {
                var property = response.Properties().FirstOrDefault(item =>
                    string.Equals(item.Name,name,StringComparison.OrdinalIgnoreCase));
                string value = property == null ? null : (string)property.Value;
                if (!string.IsNullOrWhiteSpace(value)) return value.Trim();
            }
            return null;
        }
        public static bool ValidSignature(string value)
        {
            return !string.IsNullOrWhiteSpace(value) && value.Trim() != "-" && value.Trim() != "Sign Device A";
        }
        public void Dispose() { client.Dispose(); }
    }

    public static class SamtecRequestBuilder
    {
        public static int InputType(int code) => new[] { 40, 63, 65, 158, 159, 160, 177, 181, 219, 238, 298, 299, 303, 304, 316, 317, 500, 501, 502 }.Contains(code) ? 2 : 1;
        public static Request Create(FiscalDocumentReference document, string renderedText, int officialCode)
        {
            return new Request { JobType = "Sign", InputType = document.Kind == FiscalDocumentKind.Invoice ? InputType(officialCode) : 2,
                AtxtContent = renderedText, Doc = new Doc { InvoiceDetails = new Invoicedetails {
                    InvoiceUID = document.DocumentId.ToString(), InvoiceType = officialCode,
                    CancelInvType = document.Kind == FiscalDocumentKind.Invoice ? (int?)null : 0,
                    CancelDevDailyNum = document.Kind == FiscalDocumentKind.Invoice ? (int?)null : 0 } } };
        }
    }
}
