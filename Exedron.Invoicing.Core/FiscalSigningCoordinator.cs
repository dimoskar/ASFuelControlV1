using System;
using System.Linq;

namespace Exedron.Invoicing.Core
{
    // Optional local-only preflight. It must not perform device I/O.
    public interface IFiscalSigningRequestValidator
    {
        void Validate(FiscalSigningRequest request);
    }

    // Portable execution rules; numbering, rendering, configuration and cross-stage
    // policy are supplied by the host. The resolver returns a new owned signer instance.
    public sealed class FiscalSigningCoordinator
    {
        private readonly IFiscalSigningStore store;
        private readonly Func<FiscalSigningScope, IFiscalSigner> resolve;
        public FiscalSigningCoordinator(IFiscalSigningStore store, Func<FiscalSigningScope, IFiscalSigner> resolve)
        {
            this.store = store ?? throw new ArgumentNullException(nameof(store));
            this.resolve = resolve ?? throw new ArgumentNullException(nameof(resolve));
        }

        public FiscalSigningAttempt Sign(FiscalDocumentReference document,
            Func<IFiscalDocumentLease, FiscalSigningRequest> prepare,
            bool retryDefinitiveFailure = false,
            bool supersedeSignedRequest = false)
        {
            using (var lease = store.Acquire(document))
            {
                var previous = store.Load(lease).LastOrDefault();
                if (previous != null)
                {
                    if ((previous.State == FiscalSigningState.Signed &&
                        !supersedeSignedRequest) ||
                        previous.State == FiscalSigningState.Prepared)
                    {
                        return previous;
                    }
                    if (previous.State == FiscalSigningState.Signing || previous.State == FiscalSigningState.Unknown)
                    {
                        previous = Recover(lease, previous);
                        var retried = RetryFrozenIfAllowed(lease,previous);
                        return retried ?? previous;
                    }
                    if (previous.State == FiscalSigningState.Rejected)
                    {
                        previous = Recover(lease, previous);
                        if (previous.State == FiscalSigningState.Signed) return previous;
                    }
                    var automatic = RetryFrozenIfAllowed(lease,previous);
                    if (automatic != null) return automatic;
                    if (previous.State == FiscalSigningState.Unknown) return previous;
                    if (!retryDefinitiveFailure) return previous;
                }
                if (prepare == null) throw new ArgumentNullException(nameof(prepare));
                var request = prepare(lease);
                if (request == null || request.Document.Kind != document.Kind || request.Document.DocumentId != document.DocumentId)
                    throw new InvalidOperationException("The prepared signing request belongs to a different document.");
                bool sameScope = previous != null && SameScope(
                    previous.Request.Scope, request.Scope);
                bool allowedRejectedScopeChange = previous != null &&
                    retryDefinitiveFailure &&
                    previous.State == FiscalSigningState.Rejected &&
                    SameIssuerScope(previous.Request.Scope, request.Scope);
                if (previous != null && !sameScope &&
                    !allowedRejectedScopeChange)
                {
                    throw new InvalidOperationException("A signing retry must retain its historical device and issuer scope.");
                }
                var attempt = store.Begin(lease, request, DateTime.UtcNow);
                return Dispatch(lease, attempt, false);
            }
        }

        // A durable Prepared record proves no dispatch was begun by this coordinator.
        // Explicit resume sends its original bytes; it never renders a replacement.
        public FiscalSigningAttempt ResumePrepared(FiscalDocumentReference document)
        {
            using (var lease = store.Acquire(document))
            {
                var saved = Required(lease);
                if (saved.State != FiscalSigningState.Prepared) throw new InvalidOperationException("Only a prepared signing request can be resumed.");
                return Dispatch(lease, saved, false);
            }
        }
        public FiscalSigningAttempt Recover(FiscalDocumentReference document)
        {
            using (var lease = store.Acquire(document)) return Recover(lease, Required(lease));
        }

        private FiscalSigningAttempt Dispatch(IFiscalDocumentLease lease, FiscalSigningAttempt attempt,
            bool automaticFrozenRequestRetry)
        {
            IFiscalSigner signer = null;
            try
            {
                try { signer = Resolve(attempt.Request); }
                catch (Exception ex)
                {
                    return Save(lease, attempt, FiscalSigningState.FailedBeforeDispatch, null,
                        "Local signing validation failed: " + ex.GetType().Name);
                }
                var policy = signer as IFiscalSignerAutomaticRetryPolicy;
                int dispatched = DispatchCount(lease,attempt.Request.AttemptId);
                bool retry = automaticFrozenRequestRetry;
                do
                {
                    // A failure here must prevent all external I/O. Retried calls
                    // transition the same attempt and retain the same request bytes.
                    attempt = Save(lease, attempt, FiscalSigningState.Signing, null, null, retry);
                    dispatched++;
                    FiscalSigningResult result;
                    try { result = CheckResult(attempt.Request, signer.Sign(attempt.Request)); }
                    catch (Exception ex)
                    {
                        result = FiscalSigningResult.Unknown(attempt.Request.AttemptId, null,
                            "The signing call did not return a confirmed outcome: " + ex.GetType().Name);
                    }
                    // Never swallow a failed outcome save or return an undurable signature.
                    attempt = Save(lease, attempt, result.State, result);
                    retry = policy != null && dispatched < policy.MaximumAutomaticDispatches &&
                        policy.CanRetry(attempt.Request,result);
                }
                while (retry);
                if (policy != null && dispatched >= policy.MaximumAutomaticDispatches &&
                    attempt.State == FiscalSigningState.Unknown && policy.CanRetry(attempt.Request,attempt.Result))
                {
                    var exhausted = FiscalSigningResult.Unknown(attempt.Request.AttemptId,
                        attempt.Result.Response,"Automatic signing retries were exhausted after " + dispatched +
                        " dispatches. Deferred retry remains scheduled when supported. " +
                        attempt.Result.Diagnostic);
                    attempt = Save(lease,attempt,FiscalSigningState.Unknown,exhausted);
                }
                return attempt;
            }
            finally { (signer as IDisposable)?.Dispose(); }
        }

        private FiscalSigningAttempt RetryFrozenIfAllowed(IFiscalDocumentLease lease,
            FiscalSigningAttempt saved)
        {
            if (saved == null || (saved.State != FiscalSigningState.Unknown &&
                saved.State != FiscalSigningState.Rejected) || saved.Result == null)
                return null;
            IFiscalSigner signer = null;
            bool allowed = false;
            try
            {
                signer = Resolve(saved.Request);
                var policy = signer as IFiscalSignerAutomaticRetryPolicy;
                int dispatched = DispatchCount(lease,saved.Request.AttemptId);
                if (policy != null && dispatched < policy.MaximumAutomaticDispatches &&
                    policy.CanRetry(saved.Request,saved.Result))
                    allowed = true;
                else
                {
                    var deferred = signer as IFiscalSignerDeferredRetryPolicy;
                    var delay = deferred?.DeferredRetryDelay ?? TimeSpan.Zero;
                    var now = DateTime.UtcNow;
                    allowed = deferred != null && delay > TimeSpan.Zero && now >= saved.UpdatedUtc &&
                        now - saved.UpdatedUtc >= delay &&
                        deferred.CanRetryAfterDelay(saved.Request,saved.Result);
                }
            }
            catch { return null; }
            finally { (signer as IDisposable)?.Dispose(); }
            return allowed ? Dispatch(lease,saved,true) : null;
        }

        private int DispatchCount(IFiscalDocumentLease lease, Guid attemptId) =>
            store.LoadHistory(lease,attemptId).Count(item => item.State == FiscalSigningState.Signing);

        private FiscalSigningAttempt Recover(IFiscalDocumentLease lease, FiscalSigningAttempt saved)
        {
            bool wasRejected = saved.State == FiscalSigningState.Rejected;
            if (saved.State != FiscalSigningState.Signing &&
                saved.State != FiscalSigningState.Unknown && !wasRejected)
            {
                return saved;
            }
            if (wasRejected)
            {
                saved = RecoverRecorded(lease, saved);
                if (saved.State == FiscalSigningState.Signed)
                {
                    return saved;
                }
            }
            if (saved.State == FiscalSigningState.Signing)
                saved = Save(lease, saved, FiscalSigningState.Unknown, FiscalSigningResult.Unknown(saved.Request.AttemptId,
                    null, "Signing was interrupted; the original outcome must be reconciled."));
            IFiscalSigner signer = null;
            FiscalSigningResult result;
            try
            {
                signer = Resolve(saved.Request);
                var recorded = signer as IFiscalSignerRecordedResponseRecovery;
                if (saved.State == FiscalSigningState.Unknown && recorded != null &&
                    !string.IsNullOrWhiteSpace(saved.Result?.Response))
                {
                    result = CheckResult(saved.Request, recorded.RecoverRecorded(saved.Request,
                        saved.Result.Response,saved.Result.Diagnostic));
                    if (result.State != FiscalSigningState.Unknown)
                        return Save(lease, saved, result.State, result);
                }
                var recovery = signer as IFiscalSignerRecovery;
                if (recovery == null) return saved; // No invented lookup or second Sign.
                var recoveryPolicy = signer as IFiscalSignerRecoveryPolicy;
                if (recoveryPolicy != null && !recoveryPolicy.CanRecover(
                    saved.Request, saved.Result))
                {
                    return saved;
                }
                result = CheckResult(saved.Request, recovery.Recover(saved.Request));
            }
            catch (Exception)
            {
                return saved;
            }
            finally { (signer as IDisposable)?.Dispose(); }
            if (wasRejected && saved.State == FiscalSigningState.Rejected &&
                result.State == FiscalSigningState.Unknown)
            {
                return saved;
            }
            if (result.State == saved.State)
            {
                return saved;
            }
            return Save(lease, saved, result.State, result);
        }
        private FiscalSigningAttempt RecoverRecorded(IFiscalDocumentLease lease,
            FiscalSigningAttempt saved)
        {
            if (saved?.Result == null || string.IsNullOrWhiteSpace(saved.Result.Response)) return saved;
            IFiscalSigner signer = null;
            FiscalSigningResult result;
            try
            {
                signer = Resolve(saved.Request);
                var recorded = signer as IFiscalSignerRecordedResponseRecovery;
                if (recorded == null) return saved;
                result = CheckResult(saved.Request,recorded.RecoverRecorded(saved.Request,
                    saved.Result.Response,saved.Result.Diagnostic));
            }
            catch { return saved; }
            finally { (signer as IDisposable)?.Dispose(); }
            if (result.State == saved.State) return saved;
            return Save(lease,saved,result.State,result);
        }
        private IFiscalSigner Resolve(FiscalSigningRequest request)
        {
            var signer = resolve(request.Scope);
            if (signer == null) throw new InvalidOperationException("The historical signer is unavailable.");
            try
            {
                if (signer.Capabilities.SignerKey != request.Scope.SignerKey || !signer.Capabilities.DocumentKinds.Contains(request.Document.Kind))
                    throw new InvalidOperationException("The signer does not support this document or route.");
                (signer as IFiscalSigningRequestValidator)?.Validate(request);
                return signer;
            }
            catch { (signer as IDisposable)?.Dispose(); throw; }
        }
        private FiscalSigningAttempt Required(IFiscalDocumentLease lease)
        { return store.Load(lease).LastOrDefault() ?? throw new InvalidOperationException("No saved signing request exists."); }
        private FiscalSigningAttempt Save(IFiscalDocumentLease lease, FiscalSigningAttempt old, FiscalSigningState state,
            FiscalSigningResult result = null, string diagnostic = null,
            bool automaticFrozenRequestRetry = false)
        {
            var now = DateTime.UtcNow;
            if (now < old.UpdatedUtc) now = old.UpdatedUtc;
            var updated = new FiscalSigningAttempt(old.Request, state, old.Revision + 1, old.CreatedUtc, now, result, diagnostic);
            if (automaticFrozenRequestRetry && state == FiscalSigningState.Signing &&
                !FiscalStateTransitions.CanTransitionSigning(old.State,state,true))
                throw new InvalidOperationException("The saved signing state cannot retry its frozen request.");
            store.Save(lease, old.Revision, updated);
            return updated;
        }
        private static FiscalSigningResult CheckResult(FiscalSigningRequest request, FiscalSigningResult result)
        {
            return result != null && result.AttemptId == request.AttemptId ? result :
                FiscalSigningResult.Unknown(request.AttemptId, result?.Response, "The signer returned no result for the original attempt.");
        }
        public static bool SameScope(FiscalSigningScope a, FiscalSigningScope b) => a != null && b != null &&
            a.SignerKey == b.SignerKey && a.DeviceId == b.DeviceId && a.Environment == b.Environment &&
            a.IssuerVat == b.IssuerVat && a.IssuerBranch == b.IssuerBranch;

        // A definitive rejection is authoritative evidence that the old request was
        // not signed. It may therefore be retried through a re-saved profile for the
        // same signer and issuer, while environment/VAT/branch changes remain blocked.
        public static bool SameIssuerScope(FiscalSigningScope a, FiscalSigningScope b) =>
            a != null && b != null && a.SignerKey == b.SignerKey &&
            a.Environment == b.Environment && a.IssuerVat == b.IssuerVat &&
            a.IssuerBranch == b.IssuerBranch;

    }
}
