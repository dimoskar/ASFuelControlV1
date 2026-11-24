using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using ASFuelControl.Invoicing.Persistence;
using Exedron.Invoicing.Core;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ASFuelControl.Invoicing
{
    public interface IMyDieselClientFactory
    {
        IMyDieselClient Create(MyDieselCouponCaseRecord couponCase);
    }

    public sealed class MyDieselServiceResult
    {
        public MyDieselCouponCaseRecord CouponCase { get; internal set; }
        public Guid? AttemptId { get; internal set; }
        public MyDieselOperationState OperationState { get; internal set; }
        public string ErrorCode { get; internal set; }
        public bool RequiresIntervention { get { return CouponCase != null && CouponCase.LocalStage == MyDieselCaseStage.InterventionRequired; } }
    }

    // Owns lifecycle policy. The adapter only transports; the store owns durable evidence.
    public sealed class MyDieselCouponService
    {
        private readonly SqlFiscalDatabase database;
        private readonly SqlMyDieselStore store;
        private readonly IMyDieselClientFactory clients;
        private readonly Func<DateTime> utcNow;

        public MyDieselCouponService(SqlFiscalDatabase database, IMyDieselClientFactory clientFactory, Func<DateTime> utcClock = null)
        {
            this.database = database ?? throw new ArgumentNullException(nameof(database));
            store = new SqlMyDieselStore(this.database);
            clients = clientFactory ?? throw new ArgumentNullException(nameof(clientFactory));
            utcNow = utcClock ?? (() => DateTime.UtcNow);
        }

        public MyDieselCouponCaseRecord Capture(Guid invoiceId, MyDieselCouponIdentity identity, MyDieselScope scope,
            DateTime? validUntilUtc = null, decimal? issuedLitres = null,
            decimal exciseDiscountPerLitre = MyDieselTaxRules.DefaultExciseDiscountPerLitre)
        {
            return Capture(invoiceId, identity, scope, validUntilUtc, issuedLitres,
                exciseDiscountPerLitre, false);
        }

        public MyDieselCouponCaseRecord CaptureDraft(Guid invoiceId,
            MyDieselCouponIdentity identity, MyDieselScope scope,
            DateTime? validUntilUtc = null, decimal? issuedLitres = null,
            decimal exciseDiscountPerLitre = MyDieselTaxRules.DefaultExciseDiscountPerLitre)
        {
            return Capture(invoiceId, identity, scope, validUntilUtc, issuedLitres,
                exciseDiscountPerLitre, true);
        }

        private MyDieselCouponCaseRecord Capture(Guid invoiceId,
            MyDieselCouponIdentity identity, MyDieselScope scope,
            DateTime? validUntilUtc, decimal? issuedLitres,
            decimal exciseDiscountPerLitre, bool allowUnpersistedInvoice)
        {
            if (invoiceId == Guid.Empty) throw new ArgumentException("Invoice ID is required.", nameof(invoiceId));
            if (identity == null) throw new ArgumentNullException(nameof(identity));
            if (scope == null) throw new ArgumentNullException(nameof(scope));
            if (scope.StationAmdika == null) throw new ArgumentException("The selected station AMDIKA is required.", nameof(scope));
            if (validUntilUtc.HasValue && validUntilUtc.Value.Kind != DateTimeKind.Utc) throw new ArgumentException("Coupon validity must be UTC.", nameof(validUntilUtc));
            if (issuedLitres <= 0) throw new ArgumentException("Issued litres must be positive when present.", nameof(issuedLitres));
            exciseDiscountPerLitre = MyDieselTaxRules.NormalizeExciseDiscountPerLitre(exciseDiscountPerLitre);
            IDisposable invoiceLease = allowUnpersistedInvoice
                ? store.AcquireDraftInvoiceForNewCoupon(invoiceId)
                : store.AcquireInvoiceForNewCoupon(invoiceId);
            using (invoiceLease)
            {
                MyDieselCouponCaseRecord existingCoupon = store.FindBlockingByCoupon(identity.CouponCode);
                if (existingCoupon != null)
                {
                    if (existingCoupon.LocalStage != MyDieselCaseStage.ReassignmentAvailable)
                    {
                        throw new InvalidOperationException("This myDiesel voucher is already coupled to another invoice.");
                    }

                    return ReassignAvailableCoupon(invoiceId, identity, scope, existingCoupon.CouponCaseId);
                }

                var now = Now();
                var value = new MyDieselCouponCaseRecord {
                    CouponCaseId = Guid.NewGuid(), InvoiceId = invoiceId, CouponCode = identity.CouponCode,
                    BeneficiaryVat = identity.BeneficiaryVat, CompanyVat = scope.CompanyVat, Environment = scope.Environment,
                    CredentialProfileId = scope.CredentialProfileId, ReservedBranchNum = scope.BranchNum,
                    ReservedStationAmdika = scope.StationAmdika,
                    ExciseDiscountPerLitre = exciseDiscountPerLitre,
                    LocalStage = MyDieselCaseStage.Captured, ValidUntilUtc = validUntilUtc, IssuedLitres = issuedLitres,
                    BlocksInvoice = true, BlocksCouponReuse = true, CreatedUtc = now, UpdatedUtc = now
                };
                using (var lease = store.Acquire(value.CouponCaseId)) store.Create(lease, value);
                return value;
            }
        }

        public MyDieselCouponCaseRecord Capture(Guid invoiceId, MyDieselQrCoupon qr, MyDieselScope scope,
            decimal exciseDiscountPerLitre = MyDieselTaxRules.DefaultExciseDiscountPerLitre)
        {
            if (qr == null) throw new ArgumentNullException(nameof(qr));
            return Capture(invoiceId, qr.Identity, scope, qr.ValidUntilUtc.UtcDateTime, qr.IssuedLitres, exciseDiscountPerLitre);
        }

        public MyDieselCouponCaseRecord CaptureDraft(Guid invoiceId,
            MyDieselQrCoupon qr, MyDieselScope scope,
            decimal exciseDiscountPerLitre = MyDieselTaxRules.DefaultExciseDiscountPerLitre)
        {
            if (qr == null)
            {
                throw new ArgumentNullException(nameof(qr));
            }
            DateTime validUntilUtc = qr.ValidUntilUtc.UtcDateTime;
            return CaptureDraft(invoiceId, qr.Identity, scope, validUntilUtc,
                qr.IssuedLitres, exciseDiscountPerLitre);
        }

        public MyDieselServiceResult Reserve(Guid couponCaseId)
        {
            using (var lease = store.Acquire(couponCaseId))
            {
                var value = Required(store.Load(lease));
                if (value.LocalStage == MyDieselCaseStage.ReassignmentPending)
                {
                    return new MyDieselServiceResult
                    {
                        CouponCase = value,
                        OperationState = MyDieselOperationState.Succeeded
                    };
                }
                if (value.LocalStage != MyDieselCaseStage.Captured && value.LocalStage != MyDieselCaseStage.ReserveUnknown)
                    throw new InvalidOperationException("Only a captured or reservation-unknown coupon can be reserved.");
                var request = new MyDieselLookupRequest(value.CouponCode, value.CompanyVat, value.ReservedBranchNum, value.ReservedStationAmdika);
                MyDieselAttemptRecord retry = null;
                if (value.LocalStage == MyDieselCaseStage.ReserveUnknown)
                {
                    retry = store.LoadAttempts(lease).LastOrDefault(a => a.Operation == MyDieselOperation.Query && a.State == MyDieselOperationState.Unknown);
                    if (retry == null) throw new InvalidOperationException("Reservation is unknown but its blocking query evidence is missing.");
                }
                return Execute(lease, value, MyDieselOperation.Query, LookupJson(request), client => client.Query(request), ApplyReserve, retry);
            }
        }

        public MyDieselServiceResult Release(Guid couponCaseId)
        {
            using (var lease = store.Acquire(couponCaseId))
            {
                var value = Required(store.Load(lease));
                if (value.LocalStage != MyDieselCaseStage.Reserved || MyDieselCouponStates.Parse(value.RemoteStatus) != MyDieselCouponStatus.Reserved)
                    throw new InvalidOperationException("Only an authoritatively reserved coupon can be released.");
                var request = new MyDieselLookupRequest(value.CouponCode, value.CompanyVat, value.ReservedBranchNum, value.ReservedStationAmdika);
                return Execute(lease, value, MyDieselOperation.Release, LookupJson(request), client => client.Release(request), ApplyRelease);
            }
        }

        public MyDieselCouponCaseRecord DismissRejected(Guid couponCaseId)
        {
            return DismissInvalid(couponCaseId);
        }

        public MyDieselCouponCaseRecord DismissInvalid(Guid couponCaseId)
        {
            MyDieselCouponCaseRecord initialValue;
            using (var initialLease = store.Acquire(couponCaseId))
            {
                MyDieselCouponCaseRecord loadedValue = store.Load(initialLease);
                initialValue = Required(loadedValue);
            }
            using (store.AcquireDraftInvoiceForNewCoupon(initialValue.InvoiceId))
            using (var lease = store.Acquire(couponCaseId))
            {
                MyDieselCouponCaseRecord loadedValue = store.Load(lease);
                MyDieselCouponCaseRecord value = Required(loadedValue);
                if (value.InvoiceId != initialValue.InvoiceId)
                {
                    throw new InvalidOperationException("The coupon invoice changed while removal was being prepared.");
                }

                var attempts = store.LoadAttempts(lease);
                MyDieselCouponInfo recoveredInfo;
                if (CanRecoverInactiveFinal(value, attempts, out recoveredInfo))
                {
                    ApplyInfo(value, recoveredInfo);
                    value.LocalStage = MyDieselCaseStage.Final;
                    value.BlocksInvoice = false;
                    value.BlocksCouponReuse = false;
                    Advance(lease, value);
                }

                if (!CanDismissInvalid(value, attempts))
                {
                    throw new InvalidOperationException("Only a definitively rejected, expired, or cancelled coupon can be removed from an unissued invoice.");
                }

                value.LocalStage = MyDieselCaseStage.Dismissed;
                Advance(lease, value);
                return value;
            }
        }

        public static bool CanDismissRejected(MyDieselCouponCaseRecord value)
        {
            return value != null && value.LocalStage == MyDieselCaseStage.InterventionRequired &&
                !value.BlocksInvoice && !value.BlocksCouponReuse && string.IsNullOrWhiteSpace(value.RemoteStatus) &&
                string.IsNullOrWhiteSpace(value.InvoiceMark) && !value.MarkSourceInvoiceId.HasValue;
        }

        public static bool CanReissueWithoutCancelledCoupon(MyDieselCouponCaseRecord value,
            IEnumerable<MyDieselAttemptRecord> attempts)
        {
            if (value == null || attempts == null || !IsUnissuedCoupon(value) ||
                value.BlocksInvoice || value.BlocksCouponReuse ||
                (value.LocalStage != MyDieselCaseStage.Final && value.LocalStage != MyDieselCaseStage.Dismissed))
                return false;

            var remoteStatus = MyDieselCouponStates.Parse(value.RemoteStatus);
            if (remoteStatus != MyDieselCouponStatus.Cancelled)
                return false;

            // A later successful lookup can settle a previous uncertain reservation.
            // A redemption request or an unresolved later mutation cannot be discarded.
            var evidence = attempts.ToArray();
            var cancellation = evidence.LastOrDefault(attempt =>
                attempt.Operation == MyDieselOperation.Query || attempt.Operation == MyDieselOperation.Release);
            if (cancellation?.State != MyDieselOperationState.Succeeded ||
                string.IsNullOrWhiteSpace(cancellation.ResponseBody) ||
                evidence.Any(attempt => attempt.Operation == MyDieselOperation.Redeem ||
                    (attempt.UpdatedUtc > cancellation.UpdatedUtc &&
                        (attempt.State == MyDieselOperationState.Prepared || attempt.State == MyDieselOperationState.Sending ||
                         attempt.State == MyDieselOperationState.Unknown))))
                return false;

            var coupon = ReadCouponInfo(cancellation.ResponseBody);
            return coupon?.KnownStatus == MyDieselCouponStatus.Cancelled && coupon.Code == value.CouponCode;
        }

        public static bool CanDismissInvalid(MyDieselCouponCaseRecord value,
            System.Collections.Generic.IEnumerable<MyDieselAttemptRecord> attempts)
        {
            if (value == null || attempts == null || !IsUnissuedCoupon(value))
            {
                return false;
            }

            MyDieselAttemptRecord[] attemptValues = attempts.ToArray();
            MyDieselAttemptRecord latestQuery = attemptValues.LastOrDefault(attempt =>
                attempt.Operation == MyDieselOperation.Query);
            if (CanDismissRejected(value) && latestQuery != null &&
                latestQuery.State == MyDieselOperationState.Rejected)
            {
                return true;
            }

            bool hasSuccessfulLookup = attemptValues.Any(attempt =>
                (attempt.Operation == MyDieselOperation.Query ||
                 attempt.Operation == MyDieselOperation.Release) &&
                attempt.State == MyDieselOperationState.Succeeded);
            if (IsInactiveFinal(value) && hasSuccessfulLookup)
            {
                return true;
            }

            MyDieselCouponInfo recoveredInfo;
            return CanRecoverInactiveFinal(value, attemptValues, out recoveredInfo);
        }

        public static bool CanReleaseForReassignment(MyDieselCouponCaseRecord value)
        {
            if (value == null || string.IsNullOrWhiteSpace(value.InvoiceMark) ||
                value.MarkSourceInvoiceId != value.InvoiceId)
            {
                return false;
            }

            bool supportedStage = value.LocalStage == MyDieselCaseStage.Redeemed ||
                value.LocalStage == MyDieselCaseStage.VerificationPending ||
                value.LocalStage == MyDieselCaseStage.Final ||
                value.LocalStage == MyDieselCaseStage.InterventionRequired;
            MyDieselCouponStatus remoteStatus = MyDieselCouponStates.Parse(value.RemoteStatus);
            bool redeemedRemoteStatus = IsRedeemedRemoteStatus(remoteStatus);
            return supportedStage && redeemedRemoteStatus;
        }

        public MyDieselCouponCaseRecord ReleaseDirectMyDataForReassignment(Guid couponCaseId,
            Guid replacementInvoiceId, string authorizedBy, string reason)
        {
            return ReleaseForReassignment(couponCaseId, replacementInvoiceId,
                authorizedBy, reason, true);
        }

        public MyDieselCouponCaseRecord ReassignToCorrectedInvoice(Guid couponCaseId,
            Guid replacementInvoiceId, string authorizedBy, string reason)
        {
            if (couponCaseId == Guid.Empty)
            {
                throw new ArgumentException("Coupon case ID is required.", nameof(couponCaseId));
            }

            MyDieselCouponCaseRecord currentValue;
            using (var lease = store.Acquire(couponCaseId))
            {
                MyDieselCouponCaseRecord loadedValue = store.Load(lease);
                currentValue = Required(loadedValue);
            }
            if (currentValue.LocalStage == MyDieselCaseStage.ReassignmentPending &&
                currentValue.InvoiceId == replacementInvoiceId)
            {
                return currentValue;
            }

            var identity = new MyDieselCouponIdentity(currentValue.CouponCode,
                currentValue.BeneficiaryVat);
            MyDieselScope scope = Scope(currentValue);
            if (currentValue.LocalStage != MyDieselCaseStage.ReassignmentAvailable)
            {
                ReleaseForReassignment(couponCaseId, replacementInvoiceId,
                    authorizedBy, reason, false);
            }

            return CaptureDraft(replacementInvoiceId, identity, scope, null, null,
                currentValue.ExciseDiscountPerLitre);
        }

        private MyDieselCouponCaseRecord ReleaseForReassignment(Guid couponCaseId,
            Guid replacementInvoiceId, string authorizedBy, string reason,
            bool requireDirectMyData)
        {
            if (couponCaseId == Guid.Empty)
            {
                throw new ArgumentException("Coupon case ID is required.", nameof(couponCaseId));
            }
            if (string.IsNullOrWhiteSpace(authorizedBy))
            {
                throw new ArgumentException("The administrator identity is required.", nameof(authorizedBy));
            }
            if (string.IsNullOrWhiteSpace(reason))
            {
                throw new ArgumentException("A detachment reason is required.", nameof(reason));
            }
            if (replacementInvoiceId == Guid.Empty)
            {
                throw new ArgumentException("Replacement invoice ID is required.", nameof(replacementInvoiceId));
            }

            MyDieselCouponCaseRecord initialValue;
            using (var initialLease = store.Acquire(couponCaseId))
            {
                MyDieselCouponCaseRecord loadedValue = store.Load(initialLease);
                initialValue = Required(loadedValue);
            }
            if (replacementInvoiceId == initialValue.InvoiceId)
            {
                throw new InvalidOperationException("The replacement invoice must differ from the incorrect direct-myDATA invoice.");
            }
            bool reassignmentInProgress = initialValue.LocalStage ==
                    MyDieselCaseStage.ReassignmentAvailable ||
                initialValue.LocalStage == MyDieselCaseStage.ReassignmentPending;
            if (!reassignmentInProgress &&
                !CanReleaseForReassignment(initialValue))
            {
                throw new InvalidOperationException("The voucher does not have conclusive redeemed myDiesel evidence and cannot be released for reassignment safely.");
            }

            using (IFiscalDocumentLease invoiceLease = database.EnterInvoice(initialValue.InvoiceId))
            {
                var workflowStore = new SqlInvoiceWorkflowStore(database);
                byte[] workflowBytes = workflowStore.Load(invoiceLease);
                if (workflowBytes == null)
                {
                    throw new InvalidOperationException("The invoice has no saved fiscal workflow to repair.");
                }

                string workflowJson = Encoding.UTF8.GetString(workflowBytes);
                InvoiceWorkflowSnapshot snapshot = JsonConvert.DeserializeObject<InvoiceWorkflowSnapshot>(workflowJson);
                bool directMyData = snapshot != null && snapshot.Provider != null &&
                    snapshot.Provider.ProviderKey == InvoiceProviderCatalog.MyDataKey;
                if (snapshot == null || snapshot.InvoiceId != initialValue.InvoiceId ||
                    snapshot.Provider == null || requireDirectMyData && !directMyData)
                {
                    string requiredRoute = requireDirectMyData
                        ? "a direct-myDATA invoice"
                        : "an electronically issued invoice";
                    throw new InvalidOperationException("Only a voucher coupled to " +
                        requiredRoute + " can be detached by this repair.");
                }

                List<MyDieselDetachmentAudit> audits = snapshot.MyDieselDetachments ?? new List<MyDieselDetachmentAudit>();
                MyDieselDetachmentAudit existingAudit = audits.LastOrDefault(audit => audit.CouponCaseId == couponCaseId);
                if (existingAudit != null && existingAudit.ReplacementInvoiceId != Guid.Empty &&
                    existingAudit.ReplacementInvoiceId != replacementInvoiceId)
                {
                    throw new InvalidOperationException("The voucher was already released for a different replacement invoice.");
                }
                if (snapshot.MyDieselCouponCaseId.HasValue && snapshot.MyDieselCouponCaseId.Value != couponCaseId)
                {
                    throw new InvalidOperationException("The saved invoice workflow is coupled to a different myDiesel voucher.");
                }
                if (!snapshot.MyDieselCouponCaseId.HasValue && existingAudit == null)
                {
                    throw new InvalidOperationException("The saved invoice workflow is not coupled to this myDiesel voucher.");
                }

                if (snapshot.MyDieselCouponCaseId.HasValue)
                {
                    if (existingAudit == null)
                    {
                        DateTime detachedUtc = Now();
                        existingAudit = new MyDieselDetachmentAudit
                        {
                            CouponCaseId = couponCaseId,
                            ReplacementInvoiceId = replacementInvoiceId,
                            CouponMark = initialValue.InvoiceMark,
                            PreviousProviderKey = snapshot.Provider.ProviderKey,
                            AuthorizedBy = authorizedBy.Trim(),
                            DetachedUtc = detachedUtc,
                            Reason = reason.Trim()
                        };
                        audits.Add(existingAudit);
                    }

                    snapshot.MyDieselDetachments = audits;
                    // Keep the original invoice payload, provider evidence and
                    // financial identity unchanged so its normal credit and
                    // cancellation workflows remain available.
                    snapshot.MyDieselCouponCaseId = null;
                    snapshot.MyDieselScope = null;
                    snapshot.MyDieselExciseDiscountPerLitre = null;
                    string replacementJson = JsonConvert.SerializeObject(snapshot);
                    byte[] replacementBytes = Encoding.UTF8.GetBytes(replacementJson);
                    workflowStore.ReplaceAfterMyDieselDetachment(invoiceLease, workflowBytes, replacementBytes);
                }

                using (var couponLease = store.Acquire(couponCaseId))
                {
                    MyDieselCouponCaseRecord loadedValue = store.Load(couponLease);
                    MyDieselCouponCaseRecord value = Required(loadedValue);
                    if (value.InvoiceId != initialValue.InvoiceId)
                    {
                        throw new InvalidOperationException("The coupon invoice changed while detachment was being prepared.");
                    }
                    if (value.LocalStage == MyDieselCaseStage.ReassignmentAvailable ||
                        value.LocalStage == MyDieselCaseStage.ReassignmentPending)
                    {
                        if (!value.BlocksCouponReuse ||
                            value.LocalStage == MyDieselCaseStage.ReassignmentAvailable && value.BlocksInvoice ||
                            string.IsNullOrWhiteSpace(value.InvoiceMark) ||
                            !value.MarkSourceInvoiceId.HasValue)
                        {
                            throw new InvalidOperationException("The voucher reassignment has inconsistent local safeguards.");
                        }

                        return value;
                    }
                    if (!CanReleaseForReassignment(value))
                    {
                        throw new InvalidOperationException("The voucher does not have conclusive redeemed myDiesel evidence and cannot be released for reassignment safely.");
                    }

                    value.LocalStage = MyDieselCaseStage.ReassignmentAvailable;
                    value.BlocksInvoice = false;
                    value.BlocksCouponReuse = true;
                    Advance(couponLease, value);
                    return value;
                }
            }
        }

        public MyDieselCouponCaseRecord ReassignDirectMyDataToInvoice(Guid invoiceId,
            MyDieselCouponIdentity identity, MyDieselScope scope, string authorizedBy,
            string reason)
        {
            if (invoiceId == Guid.Empty)
            {
                throw new ArgumentException("Replacement invoice ID is required.", nameof(invoiceId));
            }
            if (identity == null)
            {
                throw new ArgumentNullException(nameof(identity));
            }
            if (scope == null)
            {
                throw new ArgumentNullException(nameof(scope));
            }

            MyDieselCouponCaseRecord existingCoupon = store.FindBlockingByCoupon(identity.CouponCode);
            if (existingCoupon == null)
            {
                throw new InvalidOperationException("No redeemed myDiesel voucher is waiting for reassignment with this code.");
            }
            if (!CanUseReassignmentScope(existingCoupon, identity, scope))
            {
                throw new InvalidOperationException("The scanned voucher identity or reservation scope differs from the redeemed voucher.");
            }
            if (existingCoupon.LocalStage == MyDieselCaseStage.ReassignmentPending &&
                existingCoupon.InvoiceId == invoiceId)
            {
                return existingCoupon;
            }
            if (existingCoupon.LocalStage != MyDieselCaseStage.ReassignmentAvailable)
            {
                ReleaseDirectMyDataForReassignment(existingCoupon.CouponCaseId,
                    invoiceId, authorizedBy, reason);
            }

            return CaptureDraft(invoiceId, identity, scope, null, null,
                existingCoupon.ExciseDiscountPerLitre);
        }

        private MyDieselCouponCaseRecord ReassignAvailableCoupon(Guid invoiceId,
            MyDieselCouponIdentity identity, MyDieselScope scope, Guid couponCaseId)
        {
            using (var couponLease = store.Acquire(couponCaseId))
            {
                MyDieselCouponCaseRecord loadedValue = store.Load(couponLease);
                MyDieselCouponCaseRecord value = Required(loadedValue);
                if (value.LocalStage != MyDieselCaseStage.ReassignmentAvailable ||
                    !CanUseReassignmentScope(value, identity, scope))
                {
                    throw new InvalidOperationException("The released myDiesel voucher cannot be assigned with changed identity or reservation scope.");
                }
                if (value.InvoiceId == invoiceId)
                {
                    throw new InvalidOperationException("The myDiesel voucher must be reassigned to a different invoice.");
                }

                long expectedRevision = value.Revision;
                value.InvoiceId = invoiceId;
                value.LocalStage = MyDieselCaseStage.ReassignmentPending;
                value.BlocksInvoice = true;
                value.BlocksCouponReuse = true;
                value.UpdatedUtc = Now();
                value.Revision++;
                store.Reassign(couponLease, expectedRevision, value);
                return value;
            }
        }

        private static bool CanUseReassignmentScope(MyDieselCouponCaseRecord value,
            MyDieselCouponIdentity identity, MyDieselScope scope)
        {
            return value.CouponCode == identity.CouponCode &&
                value.BeneficiaryVat == identity.BeneficiaryVat &&
                value.Environment == scope.Environment &&
                value.CompanyVat == scope.CompanyVat &&
                value.ReservedBranchNum == scope.BranchNum &&
                value.ReservedStationAmdika == scope.StationAmdika &&
                value.CredentialProfileId == scope.CredentialProfileId;
        }

        private static bool IsRedeemedRemoteStatus(MyDieselCouponStatus remoteStatus)
        {
            bool canRedeem = MyDieselCouponStates.CanRedeem(remoteStatus);
            return canRedeem && remoteStatus != MyDieselCouponStatus.Reserved;
        }

        private static bool IsUnissuedCoupon(MyDieselCouponCaseRecord value)
        {
            return string.IsNullOrWhiteSpace(value.InvoiceMark) &&
                !value.MarkSourceInvoiceId.HasValue;
        }

        private static bool IsInactiveFinal(MyDieselCouponCaseRecord value)
        {
            MyDieselCouponStatus remoteStatus = MyDieselCouponStates.Parse(
                value.RemoteStatus);
            bool inactive = remoteStatus == MyDieselCouponStatus.Expired ||
                remoteStatus == MyDieselCouponStatus.Cancelled;
            return value.LocalStage == MyDieselCaseStage.Final && inactive &&
                !value.BlocksInvoice && !value.BlocksCouponReuse;
        }

        private static bool CanRecoverInactiveFinal(MyDieselCouponCaseRecord value,
            System.Collections.Generic.IEnumerable<MyDieselAttemptRecord> attempts,
            out MyDieselCouponInfo info)
        {
            info = null;
            if (value == null || attempts == null || !IsUnissuedCoupon(value) ||
                (value.LocalStage != MyDieselCaseStage.Captured &&
                 value.LocalStage != MyDieselCaseStage.ReserveUnknown &&
                 value.LocalStage != MyDieselCaseStage.Reserved))
            {
                return false;
            }

            MyDieselAttemptRecord[] attemptValues = attempts.ToArray();
            MyDieselAttemptRecord latestAttempt = attemptValues.LastOrDefault(attempt =>
                attempt.Operation == MyDieselOperation.Query ||
                attempt.Operation == MyDieselOperation.Release);
            if (latestAttempt == null ||
                latestAttempt.State != MyDieselOperationState.Succeeded ||
                string.IsNullOrWhiteSpace(latestAttempt.ResponseBody))
            {
                return false;
            }

            MyDieselCouponInfo candidate = ReadCouponInfo(
                latestAttempt.ResponseBody);
            if (candidate == null || candidate.Code != value.CouponCode)
            {
                return false;
            }

            MyDieselCouponStatus status = candidate.KnownStatus;
            bool inactive = status == MyDieselCouponStatus.Expired ||
                status == MyDieselCouponStatus.Cancelled;
            info = inactive ? candidate : null;
            return inactive;
        }

        private static MyDieselCouponInfo ReadCouponInfo(string responseBody)
        {
            try
            {
                JObject envelope = JObject.Parse(responseBody);
                if ((bool?)envelope["success"] != true || envelope["data"] == null ||
                    envelope["data"].Type == JTokenType.Null)
                {
                    return null;
                }

                MyDieselCouponInfo value = envelope["data"].ToObject<MyDieselCouponInfo>();
                if (value == null || string.IsNullOrWhiteSpace(value.Code))
                {
                    return null;
                }

                string normalizedCode = MyDieselCouponIdentity.NormalizeCouponCode(
                    value.Code);
                value.Code = normalizedCode;
                return value;
            }
            catch (Exception exception) when (exception is JsonException ||
                exception is InvalidOperationException ||
                exception is ArgumentException || exception is FormatException)
            {
                return null;
            }
        }

        public MyDieselServiceResult Redeem(Guid couponCaseId, Guid invoiceId, string mark)
        {
            using (var lease = store.Acquire(couponCaseId))
            {
                var value = Required(store.Load(lease));
                if (value.InvoiceId != invoiceId) throw new ArgumentException("The accepted invoice does not own this coupon case.", nameof(invoiceId));
                if (value.LocalStage != MyDieselCaseStage.Reserved && value.LocalStage != MyDieselCaseStage.InvoiceAccepted)
                    throw new InvalidOperationException("Coupon redemption cannot be repeated from its current state.");
                mark = MyDieselRedeemRequest.NormalizeMark(mark);
                if (value.LocalStage == MyDieselCaseStage.Reserved)
                {
                    value.LocalStage = MyDieselCaseStage.InvoiceAccepted; value.InvoiceMark = mark; value.MarkSourceInvoiceId = invoiceId;
                    Advance(lease, value);
                }
                else if (value.InvoiceMark != mark || value.MarkSourceInvoiceId != invoiceId)
                    throw new InvalidOperationException("The accepted invoice MARK differs from the frozen redemption request.");
                var request = new MyDieselRedeemRequest(value.CouponCode, value.CompanyVat, value.ReservedBranchNum, value.ReservedStationAmdika, mark);
                return Execute(lease, value, MyDieselOperation.Redeem, RedeemJson(request), client => client.Redeem(request), ApplyRedeem);
            }
        }

        public MyDieselServiceResult RedeemOrRecover(Guid couponCaseId, Guid invoiceId, string mark)
        {
            MyDieselCouponCaseRecord value;
            using (var lease = store.Acquire(couponCaseId)) value = Required(store.Load(lease));
            mark = MyDieselRedeemRequest.NormalizeMark(mark);
            if (value.InvoiceId != invoiceId) throw new ArgumentException("The accepted invoice does not own this coupon case.", nameof(invoiceId));
            if (value.LocalStage == MyDieselCaseStage.Reserved || value.LocalStage == MyDieselCaseStage.InvoiceAccepted)
                return Redeem(couponCaseId,invoiceId,mark);
            if (value.InvoiceMark != mark || value.MarkSourceInvoiceId != invoiceId)
            {
                if (value.LocalStage == MyDieselCaseStage.ReassignmentPending &&
                    value.MarkSourceInvoiceId.HasValue && value.MarkSourceInvoiceId.Value != invoiceId)
                {
                    return CorrectMark(couponCaseId, invoiceId, mark,
                        "Reassign redeemed voucher from an incorrect direct-myDATA invoice");
                }

                throw new InvalidOperationException("The accepted invoice MARK differs from the frozen myDiesel redemption.");
            }
            if (value.LocalStage == MyDieselCaseStage.RedeemUnknown || value.LocalStage == MyDieselCaseStage.InterventionRequired)
                return RefreshStatus(couponCaseId,true);
            if (value.LocalStage == MyDieselCaseStage.Redeemed || value.LocalStage == MyDieselCaseStage.VerificationPending || value.LocalStage == MyDieselCaseStage.Final)
                return new MyDieselServiceResult { CouponCase = value,OperationState = MyDieselOperationState.Succeeded };
            throw new InvalidOperationException("The coupon is not reserved for this invoice.");
        }

        public MyDieselServiceResult RefreshStatus(Guid couponCaseId, bool explicitUnknownReconciliation = false)
        {
            using (var lease = store.Acquire(couponCaseId))
            {
                var value = Required(store.Load(lease));
                var status = MyDieselCouponStates.Parse(value.RemoteStatus);
                bool unknown = value.LocalStage == MyDieselCaseStage.RedeemUnknown || value.LocalStage == MyDieselCaseStage.InterventionRequired;
                if (!MyDieselCouponStates.SafeForBackgroundQuery(status) && !(explicitUnknownReconciliation && unknown))
                    throw new InvalidOperationException("Query could reserve this coupon; unattended refresh is not safe in its current state.");
                var request = new MyDieselLookupRequest(value.CouponCode, value.CompanyVat,
                    value.CurrentBranchNum ?? value.ReservedBranchNum, value.CurrentStationAmdika ?? value.ReservedStationAmdika);
                return Execute(lease, value, MyDieselOperation.Query, LookupJson(request), client => client.Query(request), ApplyRefresh);
            }
        }

        public MyDieselServiceResult ChangeBranch(Guid couponCaseId, int newBranchNum, string operatorReason)
        {
            if (string.IsNullOrWhiteSpace(operatorReason)) throw new ArgumentException("A station-correction reason is required.", nameof(operatorReason));
            using (var lease = store.Acquire(couponCaseId))
            {
                var value = Required(store.Load(lease)); var status = MyDieselCouponStates.Parse(value.RemoteStatus);
                if (!MyDieselCouponStates.CanChangeBranch(status)) throw new InvalidOperationException("Station correction is not allowed for this coupon state.");
                var request = new MyDieselLookupRequest(value.CouponCode, value.CompanyVat, newBranchNum, value.ReservedStationAmdika);
                return Execute(lease, value, MyDieselOperation.ChangeBranch, LookupJson(request), client => client.ChangeBranch(request),
                    (row, result) => { ApplyRedeem(row, result); if (result.Succeeded) { row.CurrentBranchNum = newBranchNum; row.CurrentStationAmdika = row.ReservedStationAmdika; } },null,null,operatorReason);
            }
        }

        public MyDieselServiceResult CorrectMark(Guid couponCaseId, Guid invoiceId, string mark, string operatorReason)
        {
            if (invoiceId == Guid.Empty) throw new ArgumentException("Source invoice ID is required.", nameof(invoiceId));
            if (string.IsNullOrWhiteSpace(operatorReason)) throw new ArgumentException("A MARK-correction reason is required.", nameof(operatorReason));
            mark = MyDieselRedeemRequest.NormalizeMark(mark);
            using (var lease = store.Acquire(couponCaseId))
            {
                var value = Required(store.Load(lease));
                if (value.InvoiceId != invoiceId) throw new ArgumentException("The accepted invoice does not own this coupon case.", nameof(invoiceId));
                var remote = MyDieselCouponStates.Parse(value.RemoteStatus);
                if (!MyDieselCouponStates.CanRedeem(remote) || remote == MyDieselCouponStatus.Reserved)
                    throw new InvalidOperationException("MARK correction is not allowed for this coupon state.");
                MyDieselAttemptRecord original = store.LoadAttempts(lease)
                    .LastOrDefault(attempt => attempt.Operation ==
                        MyDieselOperation.Redeem &&
                        string.IsNullOrWhiteSpace(attempt.OperatorReason));
                if (original == null) throw new InvalidOperationException("The original redemption attempt is missing.");
                var request = new MyDieselRedeemRequest(value.CouponCode,value.CompanyVat,
                    value.CurrentBranchNum ?? value.ReservedBranchNum,value.CurrentStationAmdika ?? value.ReservedStationAmdika,mark);
                return Execute(lease,value,MyDieselOperation.Redeem,RedeemJson(request),client => client.Redeem(request),
                    (row,result) => {
                        if (result.State == MyDieselOperationState.Succeeded)
                        { row.InvoiceMark = mark; row.MarkSourceInvoiceId = invoiceId; }
                        ApplyRedeem(row,result);
                    },null,original.AttemptId,operatorReason);
            }
        }

        public MyDieselServiceResult CorrectInvoiceAssociationOrRecover(
            Guid couponCaseId, Guid originalInvoiceId,
            Guid replacementInvoiceId, string originalMark,
            string replacementMark, string authorizedBy, string reason)
        {
            if (couponCaseId == Guid.Empty)
            {
                throw new ArgumentException("Coupon case ID is required.",
                    nameof(couponCaseId));
            }
            if (originalInvoiceId == Guid.Empty || replacementInvoiceId ==
                Guid.Empty || originalInvoiceId == replacementInvoiceId)
            {
                throw new ArgumentException(
                    "Distinct original and replacement invoice IDs are required.");
            }
            if (string.IsNullOrWhiteSpace(authorizedBy))
            {
                throw new ArgumentException(
                    "The administrator identity is required.",
                    nameof(authorizedBy));
            }
            if (string.IsNullOrWhiteSpace(reason))
            {
                throw new ArgumentException(
                    "A correction reason is required.", nameof(reason));
            }
            string normalizedOriginalMark = MyDieselRedeemRequest.NormalizeMark(
                originalMark);
            string normalizedReplacementMark =
                MyDieselRedeemRequest.NormalizeMark(replacementMark);

            MyDieselCouponCaseRecord value;
            MyDieselAttemptRecord correctionAttempt;
            using (var lease = store.Acquire(couponCaseId))
            {
                MyDieselCouponCaseRecord loadedValue = store.Load(lease);
                value = Required(loadedValue);
                MyDieselAttemptRecord[] attempts = store.LoadAttempts(lease)
                    .ToArray();
                correctionAttempt = attempts.LastOrDefault(attempt =>
                    attempt.Operation == MyDieselOperation.Redeem &&
                    AttemptMark(attempt) == normalizedReplacementMark &&
                    attempt.OperatorReason == reason);
            }

            if (value.InvoiceId == replacementInvoiceId &&
                value.MarkSourceInvoiceId == replacementInvoiceId &&
                value.InvoiceMark == normalizedReplacementMark)
            {
                if (correctionAttempt == null || correctionAttempt.State !=
                    MyDieselOperationState.Succeeded)
                {
                    throw new InvalidOperationException(
                        "The corrected coupon association has no successful API evidence.");
                }
                PersistCorrectedWorkflowAssociation(value,
                    originalInvoiceId, replacementInvoiceId,
                    normalizedOriginalMark, authorizedBy, reason);
                VerifyCouponAssociation(couponCaseId,
                    replacementInvoiceId, normalizedReplacementMark,
                    originalInvoiceId);
                return new MyDieselServiceResult
                {
                    CouponCase = value,
                    AttemptId = correctionAttempt.AttemptId,
                    OperationState = MyDieselOperationState.Succeeded
                };
            }
            if (value.InvoiceId != originalInvoiceId ||
                value.MarkSourceInvoiceId != originalInvoiceId ||
                value.InvoiceMark != normalizedOriginalMark)
            {
                throw new InvalidOperationException(
                    "The coupon is no longer connected to the expected original invoice.");
            }

            MyDieselServiceResult correctionResult;
            if (correctionAttempt == null || correctionAttempt.State ==
                MyDieselOperationState.FailedBeforeDispatch)
            {
                correctionResult = CorrectMark(couponCaseId,
                    originalInvoiceId, normalizedReplacementMark, reason);
            }
            else
            {
                correctionResult = new MyDieselServiceResult
                {
                    CouponCase = value,
                    AttemptId = correctionAttempt.AttemptId,
                    OperationState = correctionAttempt.State,
                    ErrorCode = correctionAttempt.ErrorCode
                };
            }
            if (correctionResult.OperationState !=
                MyDieselOperationState.Succeeded)
            {
                return correctionResult;
            }

            MyDieselCouponCaseRecord correctedValue;
            using (IFiscalDocumentLease replacementLease =
                database.EnterInvoice(replacementInvoiceId))
            using (var couponLease = store.Acquire(couponCaseId))
            {
                MyDieselCouponCaseRecord loadedValue = store.Load(couponLease);
                correctedValue = Required(loadedValue);
                long expectedRevision = correctedValue.Revision;
                correctedValue = store.ReassignAfterSuccessfulCorrection(
                    couponLease, expectedRevision, originalInvoiceId,
                    replacementInvoiceId, normalizedReplacementMark,
                    correctedValue);
            }
            PersistCorrectedWorkflowAssociation(correctedValue,
                originalInvoiceId, replacementInvoiceId,
                normalizedOriginalMark, authorizedBy, reason);
            VerifyCouponAssociation(couponCaseId, replacementInvoiceId,
                normalizedReplacementMark, originalInvoiceId);
            return new MyDieselServiceResult
            {
                CouponCase = correctedValue,
                AttemptId = correctionResult.AttemptId,
                OperationState = MyDieselOperationState.Succeeded
            };
        }

        public void VerifyCouponAssociation(Guid couponCaseId,
            Guid expectedInvoiceId, string expectedMark,
            Guid invoiceThatMustNotOwnCoupon)
        {
            string normalizedMark = MyDieselRedeemRequest.NormalizeMark(
                expectedMark);
            MyDieselCouponCaseRecord coupon;
            using (var couponLease = store.Acquire(couponCaseId))
            {
                MyDieselCouponCaseRecord loadedCoupon = store.Load(
                    couponLease);
                coupon = Required(loadedCoupon);
            }
            bool localAssociation = coupon.InvoiceId == expectedInvoiceId &&
                coupon.MarkSourceInvoiceId == expectedInvoiceId &&
                coupon.InvoiceMark == normalizedMark &&
                coupon.BlocksCouponReuse;
            if (!localAssociation)
            {
                throw new InvalidOperationException(
                    "The myDiesel coupon is not attached to the expected invoice.");
            }

            var workflowStore = new SqlInvoiceWorkflowStore(database);
            using (IFiscalDocumentLease expectedLease =
                database.EnterInvoice(expectedInvoiceId))
            {
                byte[] expectedBytes = workflowStore.Load(expectedLease);
                string expectedJson = expectedBytes == null ? null :
                    Encoding.UTF8.GetString(expectedBytes);
                InvoiceWorkflowSnapshot expectedSnapshot =
                    string.IsNullOrWhiteSpace(expectedJson) ? null :
                    JsonConvert.DeserializeObject<InvoiceWorkflowSnapshot>(
                        expectedJson);
                if (expectedSnapshot == null ||
                    expectedSnapshot.MyDieselCouponCaseId != couponCaseId)
                {
                    throw new InvalidOperationException(
                        "The expected invoice workflow is not attached to the myDiesel coupon.");
                }
            }
            using (IFiscalDocumentLease excludedLease =
                database.EnterInvoice(invoiceThatMustNotOwnCoupon))
            {
                byte[] excludedBytes = workflowStore.Load(excludedLease);
                string excludedJson = excludedBytes == null ? null :
                    Encoding.UTF8.GetString(excludedBytes);
                InvoiceWorkflowSnapshot excludedSnapshot =
                    string.IsNullOrWhiteSpace(excludedJson) ? null :
                    JsonConvert.DeserializeObject<InvoiceWorkflowSnapshot>(
                        excludedJson);
                if (excludedSnapshot != null &&
                    excludedSnapshot.MyDieselCouponCaseId == couponCaseId)
                {
                    throw new InvalidOperationException(
                        "The myDiesel coupon is attached to both invoices.");
                }
            }
        }

        private void PersistCorrectedWorkflowAssociation(
            MyDieselCouponCaseRecord coupon, Guid originalInvoiceId,
            Guid replacementInvoiceId, string originalMark,
            string authorizedBy, string reason)
        {
            var workflowStore = new SqlInvoiceWorkflowStore(database);
            using (IFiscalDocumentLease originalLease =
                database.EnterInvoice(originalInvoiceId))
            {
                byte[] originalBytes = workflowStore.Load(originalLease);
                if (originalBytes == null)
                {
                    throw new InvalidOperationException(
                        "The original invoice has no saved fiscal workflow.");
                }
                string originalJson = Encoding.UTF8.GetString(originalBytes);
                InvoiceWorkflowSnapshot originalSnapshot =
                    JsonConvert.DeserializeObject<InvoiceWorkflowSnapshot>(
                        originalJson);
                if (originalSnapshot == null)
                {
                    throw new InvalidOperationException(
                        "The original invoice workflow is invalid.");
                }
                List<MyDieselDetachmentAudit> detachments =
                    originalSnapshot.MyDieselDetachments ??
                    new List<MyDieselDetachmentAudit>();
                MyDieselDetachmentAudit existingDetachment = detachments
                    .LastOrDefault(audit => audit.CouponCaseId ==
                        coupon.CouponCaseId && audit.ReplacementInvoiceId ==
                        replacementInvoiceId);
                bool originalChanged = false;
                if (existingDetachment == null)
                {
                    existingDetachment = new MyDieselDetachmentAudit
                    {
                        CouponCaseId = coupon.CouponCaseId,
                        ReplacementInvoiceId = replacementInvoiceId,
                        CouponMark = originalMark,
                        PreviousProviderKey = originalSnapshot.Provider == null
                            ? null
                            : originalSnapshot.Provider.ProviderKey,
                        AuthorizedBy = authorizedBy.Trim(),
                        DetachedUtc = Now(),
                        Reason = reason.Trim()
                    };
                    detachments.Add(existingDetachment);
                    originalChanged = true;
                }
                if (originalSnapshot.MyDieselCouponCaseId ==
                    coupon.CouponCaseId)
                {
                    originalSnapshot.MyDieselCouponCaseId = null;
                    originalSnapshot.MyDieselScope = null;
                    originalSnapshot.MyDieselExciseDiscountPerLitre = null;
                    originalChanged = true;
                }
                else if (originalSnapshot.MyDieselCouponCaseId.HasValue)
                {
                    throw new InvalidOperationException(
                        "The original invoice is connected to a different myDiesel coupon.");
                }
                if (originalChanged)
                {
                    originalSnapshot.MyDieselDetachments = detachments;
                    string updatedJson = JsonConvert.SerializeObject(
                        originalSnapshot);
                    byte[] updatedBytes = Encoding.UTF8.GetBytes(updatedJson);
                    workflowStore.ReplaceAfterMyDieselDetachment(
                        originalLease, originalBytes, updatedBytes);
                }
            }

            using (IFiscalDocumentLease replacementLease =
                database.EnterInvoice(replacementInvoiceId))
            {
                byte[] replacementBytes = workflowStore.Load(
                    replacementLease);
                if (replacementBytes == null)
                {
                    throw new InvalidOperationException(
                        "The replacement invoice has no saved fiscal workflow.");
                }
                string replacementJson = Encoding.UTF8.GetString(
                    replacementBytes);
                InvoiceWorkflowSnapshot replacementSnapshot =
                    JsonConvert.DeserializeObject<InvoiceWorkflowSnapshot>(
                        replacementJson);
                if (replacementSnapshot == null ||
                    replacementSnapshot.InvoiceId != replacementInvoiceId)
                {
                    throw new InvalidOperationException(
                        "The replacement invoice workflow is invalid.");
                }
                if (replacementSnapshot.MyDieselCouponCaseId.HasValue &&
                    replacementSnapshot.MyDieselCouponCaseId !=
                    coupon.CouponCaseId)
                {
                    throw new InvalidOperationException(
                        "The replacement invoice is connected to a different myDiesel coupon.");
                }
                bool replacementChanged =
                    replacementSnapshot.MyDieselCouponCaseId !=
                        coupon.CouponCaseId ||
                    replacementSnapshot.MyDieselScope == null ||
                    replacementSnapshot.MyDieselExciseDiscountPerLitre !=
                        coupon.ExciseDiscountPerLitre;
                if (replacementChanged)
                {
                    replacementSnapshot.Version = 2;
                    replacementSnapshot.MyDieselCouponCaseId =
                        coupon.CouponCaseId;
                    replacementSnapshot.MyDieselScope = Scope(coupon);
                    replacementSnapshot.MyDieselExciseDiscountPerLitre =
                        coupon.ExciseDiscountPerLitre;
                    string updatedJson = JsonConvert.SerializeObject(
                        replacementSnapshot);
                    byte[] updatedBytes = Encoding.UTF8.GetBytes(updatedJson);
                    workflowStore.ReplaceAfterMyDieselDetachment(
                        replacementLease, replacementBytes, updatedBytes);
                }
            }
        }

        // A type-correction batch may resume after the replacement invoice was
        // accepted or after the myDiesel call lost its response.  Never submit a
        // second MARK correction when the first request may already have reached
        // myDiesel; reconcile it with the existing safe status query instead.
        public MyDieselServiceResult CorrectMarkOrRecover(Guid couponCaseId, Guid invoiceId,
            string mark, string operatorReason)
        {
            if (invoiceId == Guid.Empty) throw new ArgumentException("Source invoice ID is required.", nameof(invoiceId));
            if (string.IsNullOrWhiteSpace(operatorReason)) throw new ArgumentException("A MARK-correction reason is required.", nameof(operatorReason));
            mark = MyDieselRedeemRequest.NormalizeMark(mark);

            MyDieselCouponCaseRecord value;
            MyDieselAttemptRecord correction = null;
            bool reconciled = false;
            using (var lease = store.Acquire(couponCaseId))
            {
                value = Required(store.Load(lease));
                if (value.InvoiceId != invoiceId)
                    throw new ArgumentException("The accepted invoice does not own this coupon case.", nameof(invoiceId));
                var attempts = store.LoadAttempts(lease);
                correction = attempts.LastOrDefault(attempt =>
                    attempt.Operation == MyDieselOperation.Redeem &&
                    AttemptMark(attempt) == mark &&
                    !string.IsNullOrWhiteSpace(attempt.OperatorReason));
                reconciled = correction != null && value.InvoiceMark == mark &&
                    attempts.Any(attempt => attempt.Operation ==
                        MyDieselOperation.Query && attempt.State ==
                        MyDieselOperationState.Succeeded &&
                        attempt.CreatedUtc >= correction.UpdatedUtc) &&
                    (value.LocalStage == MyDieselCaseStage.Redeemed ||
                     value.LocalStage == MyDieselCaseStage.VerificationPending ||
                     value.LocalStage == MyDieselCaseStage.Final);
            }

            if (correction == null)
            {
                if (value.InvoiceMark == mark)
                    throw new InvalidOperationException("The saved myDiesel MARK changed without a correction attempt.");
                return CorrectMark(couponCaseId, invoiceId, mark, operatorReason);
            }
            if (correction.State == MyDieselOperationState.Succeeded || reconciled)
                return new MyDieselServiceResult { CouponCase = value, AttemptId = correction.AttemptId,
                    OperationState = MyDieselOperationState.Succeeded };
            if (correction.State == MyDieselOperationState.Rejected)
                return new MyDieselServiceResult { CouponCase = value, AttemptId = correction.AttemptId,
                    OperationState = MyDieselOperationState.Rejected, ErrorCode = correction.ErrorCode };
            if (correction.State == MyDieselOperationState.Unknown ||
                correction.State == MyDieselOperationState.Prepared ||
                correction.State == MyDieselOperationState.Sending)
            {
                MyDieselServiceResult refresh = RefreshStatus(couponCaseId,
                    true);
                bool conclusive = refresh.OperationState ==
                        MyDieselOperationState.Succeeded &&
                    refresh.CouponCase != null &&
                    (refresh.CouponCase.LocalStage ==
                        MyDieselCaseStage.Redeemed ||
                     refresh.CouponCase.LocalStage ==
                        MyDieselCaseStage.VerificationPending ||
                     refresh.CouponCase.LocalStage == MyDieselCaseStage.Final);
                if (!conclusive)
                {
                    return refresh;
                }
                MyDieselCouponCaseRecord recovered =
                    RecordRecoveredCorrectedMark(couponCaseId, invoiceId,
                        mark);
                return new MyDieselServiceResult
                {
                    CouponCase = recovered,
                    AttemptId = correction.AttemptId,
                    OperationState = MyDieselOperationState.Succeeded
                };
            }
            if (correction.State == MyDieselOperationState.FailedBeforeDispatch)
                return CorrectMark(couponCaseId, invoiceId, mark, operatorReason);
            throw new InvalidOperationException("The saved myDiesel MARK correction has an invalid state.");
        }

        private MyDieselCouponCaseRecord RecordRecoveredCorrectedMark(
            Guid couponCaseId, Guid invoiceId, string mark)
        {
            using (var lease = store.Acquire(couponCaseId))
            {
                MyDieselCouponCaseRecord loadedValue = store.Load(lease);
                MyDieselCouponCaseRecord value = Required(loadedValue);
                if (value.InvoiceId != invoiceId)
                {
                    throw new InvalidOperationException(
                        "The coupon invoice changed during MARK reconciliation.");
                }
                if (value.InvoiceMark == mark &&
                    value.MarkSourceInvoiceId == invoiceId)
                {
                    return value;
                }
                value.InvoiceMark = mark;
                value.MarkSourceInvoiceId = invoiceId;
                Advance(lease, value);
                return value;
            }
        }

        private MyDieselServiceResult Execute(IFiscalDocumentLease lease, MyDieselCouponCaseRecord value, MyDieselOperation operation,
            string requestJson, Func<IMyDieselClient, MyDieselCallResult<MyDieselCouponInfo>> send,
            Action<MyDieselCouponCaseRecord, MyDieselCallResult<MyDieselCouponInfo>> project, MyDieselAttemptRecord retry = null,
            Guid? originalAttemptId = null, string operatorReason = null)
        {
            MyDieselAttemptRecord attempt;
            long sendingRevision;
            if (retry == null)
            {
                var now = Now();
                attempt = new MyDieselAttemptRecord { AttemptId = Guid.NewGuid(), OriginalAttemptId = originalAttemptId,
                    Operation = operation, Scope = Scope(value), OperatorReason = operatorReason,
                    RequestJson = requestJson, State = MyDieselOperationState.Prepared, CreatedUtc = now, UpdatedUtc = now };
                store.BeginAttempt(lease, attempt); sendingRevision = 1;
                attempt.State = MyDieselOperationState.Sending; attempt.Revision = sendingRevision; attempt.UpdatedUtc = Now();
                store.SaveAttempt(lease, 0, attempt);
            }
            else
            {
                attempt = retry;
                if (attempt.Operation != operation || attempt.State != MyDieselOperationState.Unknown || attempt.RequestJson != requestJson ||
                    JsonConvert.SerializeObject(attempt.Scope) != JsonConvert.SerializeObject(Scope(value)))
                    throw new InvalidOperationException("The unknown reservation cannot be retried with changed request or scope.");
                sendingRevision = attempt.Revision + 1; attempt.State = MyDieselOperationState.Sending;
                attempt.Revision = sendingRevision; attempt.UpdatedUtc = Now(); attempt.HttpStatus = null; attempt.ResponseBody = null;
                attempt.ErrorCode = null; attempt.Diagnostic = null; store.SaveAttempt(lease, sendingRevision - 1, attempt);
            }

            MyDieselCallResult<MyDieselCouponInfo> result = null;
            IMyDieselClient client = null;
            try
            {
                client = clients.Create(value);
                if (client == null) throw new InvalidOperationException("The myDiesel client factory returned no client.");
            }
            catch (Exception ex)
            {
                result = Failure(operation, MyDieselOperationState.FailedBeforeDispatch, ex);
            }
            if (client != null)
            {
                using (client)
                {
                    try { result = send(client); }
                    catch (Exception ex) { result = Failure(operation, MyDieselOperationState.Unknown, ex); }
                }
            }
            result = ValidateIdentity(value, result);
            attempt.State = result.State; attempt.Revision = sendingRevision + 1; attempt.UpdatedUtc = Now(); attempt.HttpStatus = result.HttpStatus;
            attempt.ResponseBody = result.ResponseBody; attempt.ErrorCode = result.Error == null ? null : result.Error.Code;
            attempt.Diagnostic = result.Error == null ? result.CommunicationError : result.Error.Diagnostic;
            store.SaveAttempt(lease, sendingRevision, attempt);

            project(value, result); if (result.Succeeded) value.LastCheckedUtc = attempt.UpdatedUtc;
            value.UpdatedUtc = Now(); value.Revision++;
            store.Save(lease, value.Revision - 1, value);
            return new MyDieselServiceResult { CouponCase = value, AttemptId = attempt.AttemptId,
                OperationState = result.State, ErrorCode = attempt.ErrorCode };
        }

        private static MyDieselCallResult<MyDieselCouponInfo> ValidateIdentity(MyDieselCouponCaseRecord value, MyDieselCallResult<MyDieselCouponInfo> result)
        {
            if (result == null) return Failure(MyDieselOperation.Unspecified, MyDieselOperationState.Unknown, new InvalidOperationException("No myDiesel result was returned."));
            if (result.Succeeded && (result.Data == null || result.Data.Code != value.CouponCode))
                return new MyDieselCallResult<MyDieselCouponInfo> { Operation = result.Operation, State = MyDieselOperationState.Unknown,
                    HttpStatus = result.HttpStatus, ResponseBody = result.ResponseBody,
                    Error = new MyDieselError { HttpStatus = result.HttpStatus, Code = "RESPONSE_IDENTITY_MISMATCH", Diagnostic = "Response coupon does not match the request." } };
            return result;
        }

        private static void ApplyReserve(MyDieselCouponCaseRecord value, MyDieselCallResult<MyDieselCouponInfo> result)
        {
            if (result.State == MyDieselOperationState.FailedBeforeDispatch) return;
            if (result.State == MyDieselOperationState.Unknown) { value.LocalStage = MyDieselCaseStage.ReserveUnknown; value.BlocksInvoice = value.BlocksCouponReuse = true; return; }
            if (result.State == MyDieselOperationState.Rejected) { value.LocalStage = MyDieselCaseStage.InterventionRequired; value.BlocksInvoice = value.BlocksCouponReuse = false; return; }
            ApplyInfo(value, result.Data);
            var status = result.Data.KnownStatus;
            if (status == MyDieselCouponStatus.Reserved && result.Data.Redeemable)
            { value.LocalStage = MyDieselCaseStage.Reserved; value.CurrentBranchNum = value.ReservedBranchNum;
                value.CurrentStationAmdika = value.ReservedStationAmdika; value.BlocksInvoice = value.BlocksCouponReuse = true; }
            else if (status == MyDieselCouponStatus.Active)
            { value.LocalStage = MyDieselCaseStage.Released; value.BlocksInvoice = value.BlocksCouponReuse = false; }
            else if (status == MyDieselCouponStatus.Expired || status == MyDieselCouponStatus.Cancelled)
            { value.LocalStage = MyDieselCaseStage.Final; value.BlocksInvoice = value.BlocksCouponReuse = false; }
            else { value.LocalStage = MyDieselCaseStage.InterventionRequired; value.BlocksInvoice = value.BlocksCouponReuse = true; }
        }

        private static void ApplyRelease(MyDieselCouponCaseRecord value, MyDieselCallResult<MyDieselCouponInfo> result)
        {
            if (result.State == MyDieselOperationState.FailedBeforeDispatch) return;
            if (!result.Succeeded) { value.LocalStage = MyDieselCaseStage.InterventionRequired; return; }
            ApplyInfo(value, result.Data);
            if (result.Data.KnownStatus == MyDieselCouponStatus.Active)
            { value.LocalStage = MyDieselCaseStage.Released; value.BlocksInvoice = value.BlocksCouponReuse = false; }
            else if (result.Data.KnownStatus == MyDieselCouponStatus.Expired || result.Data.KnownStatus == MyDieselCouponStatus.Cancelled)
            { value.LocalStage = MyDieselCaseStage.Final; value.BlocksInvoice = value.BlocksCouponReuse = false; }
            else value.LocalStage = MyDieselCaseStage.InterventionRequired;
        }

        private static void ApplyRedeem(MyDieselCouponCaseRecord value, MyDieselCallResult<MyDieselCouponInfo> result)
        {
            if (result.State == MyDieselOperationState.FailedBeforeDispatch) return;
            if (result.State == MyDieselOperationState.Unknown) { value.LocalStage = MyDieselCaseStage.RedeemUnknown; return; }
            if (result.State == MyDieselOperationState.Rejected) { value.LocalStage = MyDieselCaseStage.InterventionRequired; return; }
            ApplyInfo(value, result.Data); ApplyRemoteStage(value, result.Data.KnownStatus);
        }

        private static void ApplyRefresh(MyDieselCouponCaseRecord value, MyDieselCallResult<MyDieselCouponInfo> result)
        {
            if (!result.Succeeded) { if (result.State != MyDieselOperationState.FailedBeforeDispatch) value.LocalStage = MyDieselCaseStage.InterventionRequired; return; }
            ApplyInfo(value, result.Data); ApplyRemoteStage(value, result.Data.KnownStatus);
        }

        private static void ApplyRemoteStage(MyDieselCouponCaseRecord value, MyDieselCouponStatus status)
        {
            if (status == MyDieselCouponStatus.Redeemed) value.LocalStage = MyDieselCaseStage.Redeemed;
            else if (status == MyDieselCouponStatus.VerificationFailed || status == MyDieselCouponStatus.VerificationExhausted || status == MyDieselCouponStatus.VerificationInvalid)
                value.LocalStage = MyDieselCaseStage.VerificationPending;
            else if (MyDieselCouponStates.IsFinal(status))
            {
                value.LocalStage = MyDieselCaseStage.Final;
                if (status == MyDieselCouponStatus.Expired || status == MyDieselCouponStatus.Cancelled) value.BlocksInvoice = value.BlocksCouponReuse = false;
            }
            else value.LocalStage = MyDieselCaseStage.InterventionRequired;
        }

        private static void ApplyInfo(MyDieselCouponCaseRecord value, MyDieselCouponInfo info)
        {
            value.RemoteStatus = info.CouponStatus; value.Redeemable = info.Redeemable; value.IssuedLitres = info.IssuedLitres;
            value.CouponCreatedUtc = info.CreatedUtc.UtcDateTime; value.ValidUntilUtc = info.ValidUntilUtc.UtcDateTime;
            value.FuelType = info.FuelType; value.FuelCode = info.FuelCode; value.LowBalance = info.LowBalance;
            value.LowBalanceMessageEl = info.LowBalanceMessage == null ? null : info.LowBalanceMessage.El;
        }

        private void Advance(IFiscalDocumentLease lease, MyDieselCouponCaseRecord value)
        {
            value.UpdatedUtc = Now(); value.Revision++; store.Save(lease, value.Revision - 1, value);
        }

        private DateTime Now()
        {
            var value = utcNow();
            if (value.Kind != DateTimeKind.Utc) throw new InvalidOperationException("The myDiesel clock must return UTC values.");
            return value;
        }

        private static MyDieselScope Scope(MyDieselCouponCaseRecord value)
        { return new MyDieselScope(value.Environment, value.CompanyVat, value.ReservedBranchNum,
            value.CredentialProfileId, value.ReservedStationAmdika); }

        private static MyDieselCouponCaseRecord Required(MyDieselCouponCaseRecord value)
        { return value ?? throw new InvalidOperationException("The myDiesel coupon case does not exist."); }

        private static string LookupJson(MyDieselLookupRequest value)
        { return new JObject { ["couponCode"] = value.CouponCode, ["companyVat"] = value.CompanyVat,
            ["branchNum"] = value.BranchNum, ["amdika"] = value.Amdika }.ToString(Formatting.None); }

        private static string RedeemJson(MyDieselRedeemRequest value)
        { return new JObject { ["couponCode"] = value.CouponCode, ["companyVat"] = value.CompanyVat,
            ["branchNum"] = value.BranchNum, ["amdika"] = value.Amdika,
            ["invoiceType"] = value.InvoiceType, ["mark"] = value.Mark }.ToString(Formatting.None); }

        private static string AttemptMark(MyDieselAttemptRecord attempt)
        {
            if (attempt == null || string.IsNullOrWhiteSpace(attempt.RequestJson)) return null;
            try { return (string)JObject.Parse(attempt.RequestJson)["mark"]; }
            catch (JsonException) { return null; }
        }

        private static MyDieselCallResult<MyDieselCouponInfo> Failure(MyDieselOperation operation, MyDieselOperationState state, Exception error)
        { return new MyDieselCallResult<MyDieselCouponInfo> { Operation = operation, State = state, CommunicationError = error.GetType().FullName }; }
    }
}
