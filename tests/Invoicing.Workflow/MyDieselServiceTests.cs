using System;
using System.Collections.Generic;
using System.Linq;
using ASFuelControl.Invoicing;
using ASFuelControl.Invoicing.Persistence;
using Exedron.Invoicing.Core;

internal static partial class Program
{
    private static void MyDieselServiceTests()
    {
        Test("myDiesel draft capture reserves without persisting the invoice", () =>
        {
            Guid invoiceId = Guid.NewGuid();
            var factory = new DieselFactory();
            factory.Results.Enqueue((operation, caseRow) =>
                Success(operation, caseRow, "RESERVED", true));
            var service = new MyDieselCouponService(database, factory);
            MyDieselCouponIdentity identity = Identity(
                "AENT-1108-4031-5521-0302");
            MyDieselScope scope = Scope();
            Throws(() => service.Capture(invoiceId, identity, scope));

            MyDieselCouponCaseRecord coupon = service.CaptureDraft(invoiceId,
                identity, scope);
            MyDieselServiceResult reservation = service.Reserve(
                coupon.CouponCaseId);
            Equal(MyDieselCaseStage.Reserved,
                reservation.CouponCase.LocalStage);
            Execute(connection, "IF EXISTS(SELECT 1 FROM dbo.Invoice WHERE InvoiceId='" +
                invoiceId + "') RAISERROR('Draft capture persisted the invoice.',16,1);");
            MyDieselCouponCaseRecord stored = new SqlMyDieselStore(database)
                .FindBlockingByInvoice(invoiceId);
            Equal(coupon.CouponCaseId, stored.CouponCaseId);
        });
        Test("myDiesel reservation retries the same unknown request and attempt", () => {
            var factory = new DieselFactory();
            factory.Results.Enqueue((operation, caseRow) => Unknown(operation));
            factory.Results.Enqueue((operation, caseRow) => Success(operation, caseRow, "RESERVED", true));
            var service = new MyDieselCouponService(database, factory);
            var row = service.Capture(DraftInvoice(), Identity("AYNY-1022-8625-7956-7356"), Scope(), null, null, 0.375m);
            Equal(0.375m, row.ExciseDiscountPerLitre);
            var first = service.Reserve(row.CouponCaseId); Equal(MyDieselOperationState.Unknown, first.OperationState);
            Equal(MyDieselCaseStage.ReserveUnknown, first.CouponCase.LocalStage);
            var second = service.Reserve(row.CouponCaseId); Equal(MyDieselOperationState.Succeeded, second.OperationState);
            Equal(first.AttemptId, second.AttemptId); Equal(MyDieselCaseStage.Reserved, second.CouponCase.LocalStage);
            using (var lease = new SqlMyDieselStore(database).Acquire(row.CouponCaseId))
            {
                var attempts = new SqlMyDieselStore(database).LoadAttempts(lease, first.AttemptId, true);
                Equal(5, attempts.Count); Equal(MyDieselOperationState.Succeeded, attempts.Last().State);
                Check(attempts.All(a => a.RequestJson == attempts[0].RequestJson), "Unknown retry changed its exact request.");
                Equal("AMD-1", (string)Newtonsoft.Json.Linq.JObject.Parse(attempts[0].RequestJson)["amdika"]);
            }
            Equal(2, factory.Calls);
        });
        Test("myDiesel failure before dispatch remains captured and permits a clean retry", () => {
            var factory = new DieselFactory { FailCreate = true }; var service = new MyDieselCouponService(database, factory);
            var row = service.Capture(DraftInvoice(), Identity("ABEZ-1022-8625-7956-7356"), Scope());
            var failed = service.Reserve(row.CouponCaseId); Equal(MyDieselOperationState.FailedBeforeDispatch, failed.OperationState);
            Equal(MyDieselCaseStage.Captured, failed.CouponCase.LocalStage); Equal(0, factory.Calls);
            factory.FailCreate = false; factory.Results.Enqueue((operation, value) => Success(operation, value, "RESERVED", true));
            var accepted = service.Reserve(row.CouponCaseId); Equal(MyDieselCaseStage.Reserved, accepted.CouponCase.LocalStage);
            Check(accepted.AttemptId != failed.AttemptId, "A failed-before-dispatch attempt was overwritten.");
        });
        Test("myDiesel authoritative release clears both local uniqueness guards", () => {
            var factory = new DieselFactory();
            factory.Results.Enqueue((operation, caseRow) => Success(operation, caseRow, "RESERVED", true));
            factory.Results.Enqueue((operation, caseRow) => Success(operation, caseRow, "ACTIVE", true));
            var service = new MyDieselCouponService(database, factory);
            var row = service.Capture(DraftInvoice(), Identity("AHIK-1022-8625-7956-7356"), Scope());
            service.Reserve(row.CouponCaseId); var released = service.Release(row.CouponCaseId);
            Equal(MyDieselCaseStage.Released, released.CouponCase.LocalStage);
            Check(!released.CouponCase.BlocksInvoice && !released.CouponCase.BlocksCouponReuse, "Released coupon is still blocking.");
            var store = new SqlMyDieselStore(database);
            Equal(null, store.FindBlockingByInvoice(row.InvoiceId));
            Check(store.CanAttachNewCoupon(row.InvoiceId), "Released coupon still prevents attaching a replacement.");
            var replacement = service.Capture(row.InvoiceId, Identity("AKEM-1022-3310-4471-0928"), Scope());
            Equal(replacement.CouponCaseId, store.FindLatestByInvoice(row.InvoiceId).CouponCaseId);
        });
        Test("expired myDiesel coupon can be removed without another remote call", () =>
        {
            var factory = new DieselFactory();
            factory.Results.Enqueue((operation, caseRow) =>
                Success(operation, caseRow, "EXPIRED", false));
            var service = new MyDieselCouponService(database, factory);
            Guid invoiceId = DraftInvoice();
            MyDieselCouponIdentity identity = Identity(
                "ABNT-1108-4031-5521-0302");
            MyDieselScope scope = Scope();
            MyDieselCouponCaseRecord row = service.Capture(invoiceId,
                identity, scope);

            MyDieselServiceResult expired = service.Reserve(
                row.CouponCaseId);
            Equal(MyDieselCaseStage.Final, expired.CouponCase.LocalStage);
            Check(!expired.CouponCase.BlocksInvoice &&
                !expired.CouponCase.BlocksCouponReuse,
                "Expired coupon still blocks the invoice or coupon.");

            var store = new SqlMyDieselStore(database);
            MyDieselAttemptRecord[] attempts;
            using (var lease = store.Acquire(row.CouponCaseId))
            {
                attempts = store.LoadAttempts(lease).ToArray();
            }
            Check(MyDieselCouponService.CanDismissInvalid(
                expired.CouponCase, attempts),
                "Expired coupon was not offered for removal.");

            MyDieselCouponCaseRecord dismissed = service.DismissInvalid(
                row.CouponCaseId);
            Equal(MyDieselCaseStage.Dismissed, dismissed.LocalStage);
            Equal(1, factory.Calls);
            Check(store.CanAttachNewCoupon(invoiceId),
                "Dismissed expired coupon prevents adding a replacement.");
        });
        Test("date reissue requires matching authoritative myDiesel cancellation", CancelledCouponForDateReissue);
        Test("stale expired response can be removed without repeating myDiesel query", () =>
        {
            var factory = new DieselFactory();
            var service = new MyDieselCouponService(database, factory);
            Guid invoiceId = DraftInvoice();
            MyDieselCouponIdentity identity = Identity(
                "ABYN-1108-4031-5521-0302");
            MyDieselScope scope = Scope();
            MyDieselCouponCaseRecord row = service.Capture(invoiceId,
                identity, scope);
            var store = new SqlMyDieselStore(database);
            DateTime createdUtc = DateTime.UtcNow;
            var info = new MyDieselCouponInfo {
                Code = row.CouponCode,
                CouponStatus = "EXPIRED",
                Redeemable = false,
                CreatedAt = 1792648800,
                ValidUntil = 1792666800,
                IssuedLitres = 150m,
                FuelType = "DIESEL",
                FuelCode = 20,
                LowBalance = false
            };
            var responseEnvelope = new {
                success = true,
                data = info
            };
            string responseBody = Newtonsoft.Json.JsonConvert.SerializeObject(
                responseEnvelope);
            var attempt = new MyDieselAttemptRecord {
                AttemptId = Guid.NewGuid(),
                Operation = MyDieselOperation.Query,
                Scope = scope,
                RequestJson = "{\"couponCode\":\"" + row.CouponCode + "\"}",
                State = MyDieselOperationState.Prepared,
                CreatedUtc = createdUtc,
                UpdatedUtc = createdUtc
            };
            MyDieselAttemptRecord[] attempts;
            using (var lease = store.Acquire(row.CouponCaseId))
            {
                store.BeginAttempt(lease, attempt);
                attempt.State = MyDieselOperationState.Sending;
                attempt.Revision = 1;
                attempt.UpdatedUtc = createdUtc.AddSeconds(1);
                store.SaveAttempt(lease, 0, attempt);
                attempt.State = MyDieselOperationState.Succeeded;
                attempt.Revision = 2;
                attempt.UpdatedUtc = createdUtc.AddSeconds(2);
                attempt.HttpStatus = 200;
                attempt.ResponseBody = responseBody;
                store.SaveAttempt(lease, 1, attempt);
                attempts = store.LoadAttempts(lease).ToArray();
            }

            Check(MyDieselCouponService.CanDismissInvalid(row, attempts),
                "The prior successful expired response was not recoverable.");
            MyDieselCouponCaseRecord dismissed = service.DismissInvalid(
                row.CouponCaseId);
            Equal(MyDieselCaseStage.Dismissed, dismissed.LocalStage);
            Equal("EXPIRED", dismissed.RemoteStatus);
            Equal(0, factory.Calls);
        });
        Test("myDiesel redeem timeout never repeats redemption and reconciles with explicit query", () => {
            var factory = new DieselFactory();
            factory.Results.Enqueue((operation, caseRow) => Success(operation, caseRow, "RESERVED", true));
            factory.Results.Enqueue((operation, caseRow) => Unknown(operation));
            factory.Results.Enqueue((operation, caseRow) => Success(operation, caseRow, "REDEEMED", false));
            var service = new MyDieselCouponService(database, factory); var invoice = DraftInvoice();
            var row = service.Capture(invoice, Identity("AMNO-1022-8625-7956-7356"), Scope()); service.Reserve(row.CouponCaseId);
            var unknown = service.Redeem(row.CouponCaseId, invoice, "400001234567890");
            Equal(MyDieselCaseStage.RedeemUnknown, unknown.CouponCase.LocalStage);
            Throws(() => service.Redeem(row.CouponCaseId, invoice, "400001234567890"));
            var reconciled = service.RefreshStatus(row.CouponCaseId, true);
            Equal(MyDieselCaseStage.Redeemed, reconciled.CouponCase.LocalStage);
            Equal("400001234567890", reconciled.CouponCase.InvoiceMark); Equal(3, factory.Calls);
        });
        Test("myDiesel query replaces a stale verified state with verification invalid", () =>
        {
            var factory = new DieselFactory();
            factory.Results.Enqueue((operation, caseRow) =>
                Success(operation, caseRow, "RESERVED", true));
            factory.Results.Enqueue((operation, caseRow) =>
                Success(operation, caseRow, "VERIFIED", false));
            factory.Results.Enqueue((operation, caseRow) =>
                Success(operation, caseRow, "VERIFICATION_INVALID", false));
            var service = new MyDieselCouponService(database, factory);
            Guid invoiceId = DraftInvoice();
            MyDieselCouponIdentity identity = Identity(
                "AEBP-1109-4226-7742-7204");
            MyDieselScope scope = Scope();
            MyDieselCouponCaseRecord coupon = service.Capture(invoiceId,
                identity, scope);
            service.Reserve(coupon.CouponCaseId);
            MyDieselServiceResult verified = service.Redeem(
                coupon.CouponCaseId, invoiceId, "400015978281582");
            Equal(MyDieselCaseStage.Final, verified.CouponCase.LocalStage);
            Equal("VERIFIED", verified.CouponCase.RemoteStatus);

            MyDieselServiceResult refreshed = service.RefreshStatus(
                coupon.CouponCaseId);

            Equal(MyDieselCaseStage.VerificationPending,
                refreshed.CouponCase.LocalStage);
            Equal("VERIFICATION_INVALID",
                refreshed.CouponCase.RemoteStatus);
            var store = new SqlMyDieselStore(database);
            MyDieselCouponCaseRecord persisted;
            using (IFiscalDocumentLease lease = store.Acquire(
                coupon.CouponCaseId))
            {
                persisted = store.Load(lease);
            }
            Equal(MyDieselCaseStage.VerificationPending,
                persisted.LocalStage);
            Equal("VERIFICATION_INVALID", persisted.RemoteStatus);
            Check(MyDieselCouponService.CanReleaseForReassignment(persisted),
                "The authoritative invalid status was not selectable for correction.");
        });
        Test("myDiesel rejects a successful envelope for a different coupon identity", () => {
            var factory = new DieselFactory();
            factory.Results.Enqueue((operation, caseRow) => {
                var reply = Success(operation, caseRow, "RESERVED", true); reply.Data.Code = "APTY-1022-8625-7956-7356"; return reply;
            });
            var service = new MyDieselCouponService(database, factory);
            var row = service.Capture(DraftInvoice(), Identity("AOPX-1022-8625-7956-7356"), Scope());
            var result = service.Reserve(row.CouponCaseId);
            Equal(MyDieselOperationState.Unknown, result.OperationState); Equal(MyDieselCaseStage.ReserveUnknown, result.CouponCase.LocalStage);
            Equal("RESPONSE_IDENTITY_MISMATCH", result.ErrorCode);
        });
        Test("myDiesel administrator corrections retain reason and original redemption link", () => {
            var factory = new DieselFactory();
            factory.Results.Enqueue((operation, caseRow) => Success(operation, caseRow, "RESERVED", true));
            factory.Results.Enqueue((operation, caseRow) => Success(operation, caseRow, "REDEEMED", false));
            factory.Results.Enqueue((operation, caseRow) => Success(operation, caseRow, "REDEEMED", false));
            factory.Results.Enqueue((operation, caseRow) => Success(operation, caseRow, "REDEEMED", false));
            var service = new MyDieselCouponService(database,factory); var invoice = DraftInvoice();
            var row = service.Capture(invoice,Identity("ANTY-1022-8625-7956-7356"),Scope()); service.Reserve(row.CouponCaseId);
            var redeemed = service.Redeem(row.CouponCaseId,invoice,"400001234567890");
            bool missingReasonRejected = false;
            try { service.CorrectMark(row.CouponCaseId,invoice,"400001234567891",""); }
            catch (ArgumentException) { missingReasonRejected = true; }
            Check(missingReasonRejected,"MARK correction accepted an empty administrator reason.");
            var corrected = service.CorrectMark(row.CouponCaseId,invoice,"400001234567891","Διόρθωση αποδεκτού παραστατικού");
            Equal("400001234567891",corrected.CouponCase.InvoiceMark);
            var branch = service.ChangeBranch(row.CouponCaseId,7,"Διόρθωση επιλεγμένου πρατηρίου");
            Equal(7,branch.CouponCase.CurrentBranchNum);
            using (var lease = new SqlMyDieselStore(database).Acquire(row.CouponCaseId))
            {
                var attempts = new SqlMyDieselStore(database).LoadAttempts(lease);
                var redeems = attempts.Where(a => a.Operation == MyDieselOperation.Redeem).ToArray();
                Equal(2,redeems.Length); Equal(redeemed.AttemptId,redeems[1].OriginalAttemptId);
                Equal("Διόρθωση αποδεκτού παραστατικού",redeems[1].OperatorReason);
                Equal("Διόρθωση επιλεγμένου πρατηρίου",attempts.Last().OperatorReason);
            }
        });
        Test("myDiesel MARK correction resumes without repeating an uncertain correction", () => {
            var factory = new DieselFactory();
            factory.Results.Enqueue((operation, caseRow) => Success(operation, caseRow, "RESERVED", true));
            factory.Results.Enqueue((operation, caseRow) => Success(operation, caseRow, "REDEEMED", false));
            factory.Results.Enqueue((operation, caseRow) => Unknown(operation));
            factory.Results.Enqueue((operation, caseRow) => Success(operation, caseRow, "REDEEMED", false));
            var service = new MyDieselCouponService(database,factory); var invoice = DraftInvoice();
            var row = service.Capture(invoice,Identity("AXTY-1022-8625-7956-7356"),Scope());
            service.Reserve(row.CouponCaseId);
            service.Redeem(row.CouponCaseId,invoice,"400001234567890");

            var uncertain = service.CorrectMarkOrRecover(row.CouponCaseId,invoice,
                "400001234567891","Διόρθωση τύπου 11.1 σε 1.1");
            Equal(MyDieselOperationState.Unknown,uncertain.OperationState);
            Equal(MyDieselCaseStage.RedeemUnknown,uncertain.CouponCase.LocalStage);
            var recovered = service.CorrectMarkOrRecover(row.CouponCaseId,invoice,
                "400001234567891","Διόρθωση τύπου 11.1 σε 1.1");
            Equal(MyDieselOperationState.Succeeded,recovered.OperationState);
            Equal("400001234567891",recovered.CouponCase.InvoiceMark);
            Equal(4,factory.Calls);

            var idempotent = service.CorrectMarkOrRecover(row.CouponCaseId,invoice,
                "400001234567891","Διόρθωση τύπου 11.1 σε 1.1");
            Equal(MyDieselOperationState.Succeeded,idempotent.OperationState);
            Equal(4,factory.Calls);
            using (var lease = new SqlMyDieselStore(database).Acquire(row.CouponCaseId))
                Equal(2,new SqlMyDieselStore(database).LoadAttempts(lease)
                    .Count(attempt => attempt.Operation == MyDieselOperation.Redeem));
        });
        Test("accepted provider invoice redeems myDiesel before print and freezes the coupon in snapshot v2", () => {
            var source = new WorkflowSource(); var invoice = source.Source.Id;
            DraftInvoice(invoice);
            var factory = new DieselFactory();
            factory.Results.Enqueue((operation, caseRow) => Success(operation,caseRow,"RESERVED",true));
            factory.Results.Enqueue((operation, caseRow) => Success(operation,caseRow,"REDEEMED",false));
            var couponService = new MyDieselCouponService(database,factory);
            var scope = new MyDieselScope(FiscalEnvironment.Test,"000000000",0,"uat-fixture","AMD-0");
            var coupon = couponService.Capture(invoice,new MyDieselCouponIdentity("AEMN-1022-8625-7956-7356","111111111"),scope,null,null,0.375m);
            couponService.Reserve(coupon.CouponCaseId);
            ProviderRoute provider = Route(InvoiceProviderCatalog.ITimologiaKey);
            source.Snapshot = new InvoiceWorkflowSnapshot { Version = 2,InvoiceId = invoice,Provider = provider,
                Invoice = source.Source.Prepare(invoice,provider),PrintDestination = "test",PrintFormat = "test/v1",
                PrintContent = System.Text.Encoding.UTF8.GetBytes("invoice"),MyDieselCouponCaseId = coupon.CouponCaseId,MyDieselScope = scope,
                MyDieselExciseDiscountPerLitre = coupon.ExciseDiscountPerLitre };
            var http = new Http(invoice,InvoiceProviderCatalog.ITimologiaKey) {
                InvoicePost = body => Reply("{\"data\":{\"ext_system_id\":\"" + invoice.ToString("N") + "\",\"uid\":\"UID\",\"mark\":\"400001234567890\",\"authentication_code\":\"HASH\",\"signature_code\":\"PROVIDER-SIGNATURE\",\"web_view\":\"https://example.invalid/qr\"}}") };
            var printer = new Printer(); var workflow = Workflow(http,printer,myDiesel:new DieselCoordinator(couponService));
            var result = workflow.Process(invoice,source);
            Equal("Redeemed",result.MyDieselState); Equal("HandedOff",result.Print.State); Equal(1,printer.Calls);
            using (var lease = database.EnterInvoice(invoice))
            {
                var saved = Newtonsoft.Json.JsonConvert.DeserializeObject<InvoiceWorkflowSnapshot>(System.Text.Encoding.UTF8.GetString(new SqlInvoiceWorkflowStore(database).Load(lease)));
                Equal(2,saved.Version); Equal(coupon.CouponCaseId,saved.MyDieselCouponCaseId); Equal(0.375m,saved.MyDieselExciseDiscountPerLitre);
            }
        });
        Test("direct myDATA workflow rejects a newly coupled myDiesel voucher before dispatch", () => {
            var source = new WorkflowSource(); var invoice = source.Source.Id;
            DraftInvoice(invoice);
            var factory = new DieselFactory();
            factory.Results.Enqueue((operation, caseRow) => Success(operation,caseRow,"RESERVED",true));
            var couponService = new MyDieselCouponService(database,factory);
            var scope = new MyDieselScope(FiscalEnvironment.Test,"000000000",0,"uat-fixture","AMD-0");
            var coupon = couponService.Capture(invoice,new MyDieselCouponIdentity("AEMY-1108-4031-5521-0302","111111111"),scope);
            couponService.Reserve(coupon.CouponCaseId);
            ProviderRoute directMyData = Route(InvoiceProviderCatalog.MyDataKey);
            source.Snapshot = new InvoiceWorkflowSnapshot { Version = 2,InvoiceId = invoice,Provider = directMyData,
                Invoice = source.Source.Prepare(invoice,directMyData),PrintDestination = "test",PrintFormat = "test/v1",
                PrintContent = System.Text.Encoding.UTF8.GetBytes("invoice"),MyDieselCouponCaseId = coupon.CouponCaseId,MyDieselScope = scope };
            var http = new Http(invoice,InvoiceProviderCatalog.MyDataKey);
            Throws(() => Workflow(http,new Printer(),myDiesel:new DieselCoordinator(couponService)).Process(invoice,source));
            Equal(0,http.Posts);
            Equal(1,factory.Calls);
        });
        Test("redeemed direct-myDATA voucher moves from a finalized invoice and corrects MARK after provider acceptance", () => {
            var oldSource = new WorkflowSource(); Guid oldInvoiceId = oldSource.Source.Id;
            DraftInvoice(oldInvoiceId);
            var factory = new DieselFactory();
            factory.Results.Enqueue((operation, caseRow) => Success(operation,caseRow,"RESERVED",true));
            factory.Results.Enqueue((operation, caseRow) => Success(operation,caseRow,"REDEEMED",false));
            factory.Results.Enqueue((operation, caseRow) => Success(operation,caseRow,"REDEEMED",false));
            var couponService = new MyDieselCouponService(database,factory);
            var scope = new MyDieselScope(FiscalEnvironment.Test,"000000000",0,"uat-fixture","AMD-0");
            var identity = new MyDieselCouponIdentity("AMTY-1108-4031-5521-0302","111111111");
            MyDieselCouponCaseRecord coupon = couponService.Capture(oldInvoiceId,identity,scope,null,null,0.375m);
            couponService.Reserve(coupon.CouponCaseId);
            couponService.Redeem(coupon.CouponCaseId,oldInvoiceId,"400001234567890");
            ProviderRoute directMyData = Route(InvoiceProviderCatalog.MyDataKey);
            var oldSnapshot = new InvoiceWorkflowSnapshot { Version = 2,InvoiceId = oldInvoiceId,Provider = directMyData,
                Invoice = oldSource.Source.Prepare(oldInvoiceId,directMyData),PrintDestination = "old",PrintFormat = "test/v1",
                PrintContent = System.Text.Encoding.UTF8.GetBytes("old invoice"),MyDieselCouponCaseId = coupon.CouponCaseId,
                MyDieselScope = scope,MyDieselExciseDiscountPerLitre = coupon.ExciseDiscountPerLitre };
            using (var oldLease = database.EnterInvoice(oldInvoiceId))
                new SqlInvoiceWorkflowStore(database).Save(oldLease,System.Text.Encoding.UTF8.GetBytes(Newtonsoft.Json.JsonConvert.SerializeObject(oldSnapshot)));
            Execute(connection,"UPDATE dbo.Invoice SET IsPrinted=1 WHERE InvoiceId='" + oldInvoiceId + "';");

            var newSource = new WorkflowSource(); Guid newInvoiceId = newSource.Source.Id;
            DraftInvoice(newInvoiceId);
            MyDieselCouponCaseRecord reassigned = couponService.ReassignDirectMyDataToInvoice(newInvoiceId,identity,scope,"administrator","Wrong invoice type used direct myDATA");
            Equal(MyDieselCaseStage.ReassignmentPending,reassigned.LocalStage);
            Equal(newInvoiceId,reassigned.InvoiceId);
            Equal(oldInvoiceId,reassigned.MarkSourceInvoiceId);
            Equal("400001234567890",reassigned.InvoiceMark);
            using (var oldLease = database.EnterInvoice(oldInvoiceId))
            {
                var savedOld = Newtonsoft.Json.JsonConvert.DeserializeObject<InvoiceWorkflowSnapshot>(System.Text.Encoding.UTF8.GetString(new SqlInvoiceWorkflowStore(database).Load(oldLease)));
                Equal(null,savedOld.MyDieselCouponCaseId);
                Equal(1,savedOld.MyDieselDetachments.Count);
                Equal(coupon.CouponCaseId,savedOld.MyDieselDetachments[0].CouponCaseId);
                Equal(newInvoiceId,savedOld.MyDieselDetachments[0].ReplacementInvoiceId);
                Equal("400001234567890",savedOld.MyDieselDetachments[0].CouponMark);
            }

            ProviderRoute provider = Route(InvoiceProviderCatalog.ITimologiaKey);
            newSource.Snapshot = new InvoiceWorkflowSnapshot { Version = 2,InvoiceId = newInvoiceId,Provider = provider,
                Invoice = newSource.Source.Prepare(newInvoiceId,provider),PrintDestination = "new",PrintFormat = "test/v1",
                PrintContent = System.Text.Encoding.UTF8.GetBytes("new invoice"),MyDieselCouponCaseId = coupon.CouponCaseId,
                MyDieselScope = scope,MyDieselExciseDiscountPerLitre = coupon.ExciseDiscountPerLitre };
            var http = new Http(newInvoiceId,InvoiceProviderCatalog.ITimologiaKey) {
                InvoicePost = body => Reply("{\"data\":{\"ext_system_id\":\"" + newInvoiceId.ToString("N") + "\",\"uid\":\"UID-NEW\",\"mark\":\"400001234567891\",\"authentication_code\":\"HASH\",\"signature_code\":\"PROVIDER-SIGNATURE\",\"web_view\":\"https://example.invalid/new-qr\"}}") };
            InvoiceWorkflowResult result = Workflow(http,new Printer(),myDiesel:new DieselCoordinator(couponService)).Process(newInvoiceId,newSource);
            Equal("Redeemed",result.MyDieselState);
            MyDieselCouponCaseRecord corrected = new SqlMyDieselStore(database).FindLatestByInvoice(newInvoiceId);
            Equal(MyDieselCaseStage.Redeemed,corrected.LocalStage);
            Equal("400001234567891",corrected.InvoiceMark);
            Equal(newInvoiceId,corrected.MarkSourceInvoiceId);
            Equal(3,factory.Calls);
        });
        Test("redeemed provider voucher moves to a correction replacement without a second scan", delegate
        {
            var oldSource = new WorkflowSource();
            Guid oldInvoiceId = oldSource.Source.Id;
            DraftInvoice(oldInvoiceId);
            var factory = new DieselFactory();
            factory.Results.Enqueue((operation, caseRow) =>
                Success(operation, caseRow, "RESERVED", true));
            factory.Results.Enqueue((operation, caseRow) =>
                Success(operation, caseRow, "REDEEMED", false));
            var couponService = new MyDieselCouponService(database, factory);
            var scope = new MyDieselScope(FiscalEnvironment.Test,
                "000000000", 0, "uat-fixture", "AMD-0");
            var identity = new MyDieselCouponIdentity(
                "ABTY-1108-4031-5521-0302", "111111111");
            MyDieselCouponCaseRecord coupon = couponService.Capture(
                oldInvoiceId, identity, scope, null, null, 0.375m);
            couponService.Reserve(coupon.CouponCaseId);
            couponService.Redeem(coupon.CouponCaseId, oldInvoiceId,
                "400001234567892");
            ProviderRoute provider = Route(
                InvoiceProviderCatalog.ITimologiaKey);
            InvoiceBuildRequest request = oldSource.Source.Prepare(
                oldInvoiceId, provider);
            byte[] printContent = System.Text.Encoding.UTF8.GetBytes(
                "provider invoice");
            var oldSnapshot = new InvoiceWorkflowSnapshot
            {
                Version = 2,
                InvoiceId = oldInvoiceId,
                Provider = provider,
                Invoice = request,
                PrintDestination = "old",
                PrintFormat = "test/v1",
                PrintContent = printContent,
                MyDieselCouponCaseId = coupon.CouponCaseId,
                MyDieselScope = scope,
                MyDieselExciseDiscountPerLitre =
                    coupon.ExciseDiscountPerLitre
            };
            string snapshotJson = Newtonsoft.Json.JsonConvert.SerializeObject(
                oldSnapshot);
            byte[] snapshotBytes = System.Text.Encoding.UTF8.GetBytes(
                snapshotJson);
            using (var oldLease = database.EnterInvoice(oldInvoiceId))
            {
                var workflowStore = new SqlInvoiceWorkflowStore(database);
                workflowStore.Save(oldLease, snapshotBytes);
            }

            Guid replacementInvoiceId = DraftInvoice();
            MyDieselCouponCaseRecord reassigned =
                couponService.ReassignToCorrectedInvoice(
                    coupon.CouponCaseId, replacementInvoiceId,
                    "administrator", "AADE invoice-data correction");

            Equal(MyDieselCaseStage.ReassignmentPending,
                reassigned.LocalStage);
            Equal(replacementInvoiceId, reassigned.InvoiceId);
            Equal(oldInvoiceId, reassigned.MarkSourceInvoiceId);
            using (var oldLease = database.EnterInvoice(oldInvoiceId))
            {
                var workflowStore = new SqlInvoiceWorkflowStore(database);
                byte[] savedBytes = workflowStore.Load(oldLease);
                string savedJson = System.Text.Encoding.UTF8.GetString(
                    savedBytes);
                InvoiceWorkflowSnapshot savedOld =
                    Newtonsoft.Json.JsonConvert.DeserializeObject<
                        InvoiceWorkflowSnapshot>(savedJson);
                Equal(null, savedOld.MyDieselCouponCaseId);
                Equal(1, savedOld.MyDieselDetachments.Count);
                Equal(InvoiceProviderCatalog.ITimologiaKey,
                    savedOld.MyDieselDetachments[0].PreviousProviderKey);
                Equal(replacementInvoiceId,
                    savedOld.MyDieselDetachments[0].ReplacementInvoiceId);
            }
        });
        Test("myDiesel correction endpoint leaves coupon attached to exactly one invoice", delegate
        {
            var originalSource = new WorkflowSource();
            Guid originalInvoiceId = originalSource.Source.Id;
            DraftInvoice(originalInvoiceId);
            var replacementSource = new WorkflowSource();
            Guid replacementInvoiceId = replacementSource.Source.Id;
            DraftInvoice(replacementInvoiceId);
            var factory = new DieselFactory();
            factory.Results.Enqueue((operation, caseRow) =>
                Success(operation, caseRow, "RESERVED", true));
            factory.Results.Enqueue((operation, caseRow) =>
                Success(operation, caseRow, "REDEEMED", false));
            factory.Results.Enqueue((operation, caseRow) =>
                Success(operation, caseRow, "REDEEMED", false));
            var couponService = new MyDieselCouponService(database, factory);
            var scope = new MyDieselScope(FiscalEnvironment.Test,
                "000000000", 0, "uat-fixture", "AMD-0");
            var identity = new MyDieselCouponIdentity(
                "ATKE-1108-4031-5521-0302", "111111111");
            MyDieselCouponCaseRecord coupon = couponService.Capture(
                originalInvoiceId, identity, scope, null, null, 0.375m);
            couponService.Reserve(coupon.CouponCaseId);
            const string originalMark = "400001234567893";
            const string replacementMark = "400001234567894";
            couponService.Redeem(coupon.CouponCaseId, originalInvoiceId,
                originalMark);
            ProviderRoute provider = Route(
                InvoiceProviderCatalog.ITimologiaKey);
            InvoiceBuildRequest originalRequest =
                originalSource.Source.Prepare(originalInvoiceId, provider);
            InvoiceBuildRequest replacementRequest =
                replacementSource.Source.Prepare(replacementInvoiceId,
                    provider);
            byte[] printContent = System.Text.Encoding.UTF8.GetBytes(
                "correction invoice");
            var originalSnapshot = new InvoiceWorkflowSnapshot
            {
                Version = 2,
                InvoiceId = originalInvoiceId,
                Provider = provider,
                Invoice = originalRequest,
                PrintDestination = "old",
                PrintFormat = "test/v1",
                PrintContent = printContent,
                MyDieselCouponCaseId = coupon.CouponCaseId,
                MyDieselScope = scope,
                MyDieselExciseDiscountPerLitre =
                    coupon.ExciseDiscountPerLitre
            };
            var replacementSnapshot = new InvoiceWorkflowSnapshot
            {
                InvoiceId = replacementInvoiceId,
                Provider = provider,
                Invoice = replacementRequest,
                PrintDestination = "new",
                PrintFormat = "test/v1",
                PrintContent = printContent
            };
            var workflowStore = new SqlInvoiceWorkflowStore(database);
            string originalJson =
                Newtonsoft.Json.JsonConvert.SerializeObject(originalSnapshot);
            byte[] originalBytes = System.Text.Encoding.UTF8.GetBytes(
                originalJson);
            using (var originalLease = database.EnterInvoice(
                originalInvoiceId))
            {
                workflowStore.Save(originalLease, originalBytes);
            }
            string replacementJson =
                Newtonsoft.Json.JsonConvert.SerializeObject(
                    replacementSnapshot);
            byte[] replacementBytes = System.Text.Encoding.UTF8.GetBytes(
                replacementJson);
            using (var replacementLease = database.EnterInvoice(
                replacementInvoiceId))
            {
                workflowStore.Save(replacementLease, replacementBytes);
            }

            const string correctionReason =
                "AADE invoice association correction";
            MyDieselServiceResult result =
                couponService.CorrectInvoiceAssociationOrRecover(
                    coupon.CouponCaseId, originalInvoiceId,
                    replacementInvoiceId, originalMark, replacementMark,
                    "administrator", correctionReason);

            Equal(MyDieselOperationState.Succeeded,
                result.OperationState);
            Equal(replacementInvoiceId, result.CouponCase.InvoiceId);
            Equal(replacementInvoiceId,
                result.CouponCase.MarkSourceInvoiceId);
            Equal(replacementMark, result.CouponCase.InvoiceMark);
            using (var originalLease = database.EnterInvoice(
                originalInvoiceId))
            {
                byte[] savedBytes = workflowStore.Load(originalLease);
                string savedJson = System.Text.Encoding.UTF8.GetString(
                    savedBytes);
                InvoiceWorkflowSnapshot savedOriginal =
                    Newtonsoft.Json.JsonConvert.DeserializeObject<
                        InvoiceWorkflowSnapshot>(savedJson);
                Equal(null, savedOriginal.MyDieselCouponCaseId);
            }
            using (var replacementLease = database.EnterInvoice(
                replacementInvoiceId))
            {
                byte[] savedBytes = workflowStore.Load(replacementLease);
                string savedJson = System.Text.Encoding.UTF8.GetString(
                    savedBytes);
                InvoiceWorkflowSnapshot savedReplacement =
                    Newtonsoft.Json.JsonConvert.DeserializeObject<
                        InvoiceWorkflowSnapshot>(savedJson);
                Equal(coupon.CouponCaseId,
                    savedReplacement.MyDieselCouponCaseId);
            }
        });
        Test("rejected myDiesel correction keeps coupon attached to original invoice", delegate
        {
            var originalSource = new WorkflowSource();
            Guid originalInvoiceId = originalSource.Source.Id;
            DraftInvoice(originalInvoiceId);
            Guid replacementInvoiceId = DraftInvoice();
            var factory = new DieselFactory();
            factory.Results.Enqueue((operation, caseRow) =>
                Success(operation, caseRow, "RESERVED", true));
            factory.Results.Enqueue((operation, caseRow) =>
                Success(operation, caseRow, "REDEEMED", false));
            factory.Results.Enqueue((operation, caseRow) =>
                new MyDieselCallResult<MyDieselCouponInfo>
                {
                    Operation = operation,
                    State = MyDieselOperationState.Rejected,
                    HttpStatus = 400,
                    Error = new MyDieselError
                    {
                        HttpStatus = 400,
                        Code = "COUPON_STATUS_INVALID"
                    }
                });
            var couponService = new MyDieselCouponService(database, factory);
            MyDieselScope scope = Scope();
            MyDieselCouponIdentity identity = Identity(
                "APTE-1108-4031-5521-0302");
            MyDieselCouponCaseRecord coupon = couponService.Capture(
                originalInvoiceId, identity, scope);
            couponService.Reserve(coupon.CouponCaseId);
            const string originalMark = "400001234567895";
            couponService.Redeem(coupon.CouponCaseId, originalInvoiceId,
                originalMark);
            ProviderRoute provider = Route(
                InvoiceProviderCatalog.ITimologiaKey);
            InvoiceBuildRequest request = originalSource.Source.Prepare(
                originalInvoiceId, provider);
            var originalSnapshot = new InvoiceWorkflowSnapshot
            {
                Version = 2,
                InvoiceId = originalInvoiceId,
                Provider = provider,
                Invoice = request,
                PrintDestination = "old",
                PrintFormat = "test/v1",
                PrintContent = System.Text.Encoding.UTF8.GetBytes("old"),
                MyDieselCouponCaseId = coupon.CouponCaseId,
                MyDieselScope = scope,
                MyDieselExciseDiscountPerLitre =
                    coupon.ExciseDiscountPerLitre
            };
            string originalJson =
                Newtonsoft.Json.JsonConvert.SerializeObject(originalSnapshot);
            byte[] originalBytes = System.Text.Encoding.UTF8.GetBytes(
                originalJson);
            using (var originalLease = database.EnterInvoice(
                originalInvoiceId))
            {
                var workflowStore = new SqlInvoiceWorkflowStore(database);
                workflowStore.Save(originalLease, originalBytes);
            }

            MyDieselServiceResult result =
                couponService.CorrectInvoiceAssociationOrRecover(
                    coupon.CouponCaseId, originalInvoiceId,
                    replacementInvoiceId, originalMark,
                    "400001234567896", "administrator",
                    "Rejected AADE correction fixture");

            Equal(MyDieselOperationState.Rejected,
                result.OperationState);
            Equal(originalInvoiceId, result.CouponCase.InvoiceId);
            Equal(originalInvoiceId,
                result.CouponCase.MarkSourceInvoiceId);
            Equal(originalMark, result.CouponCase.InvoiceMark);
            couponService.VerifyCouponAssociation(coupon.CouponCaseId,
                originalInvoiceId, originalMark, replacementInvoiceId);
        });
        Test("iTimologia legacy recovery redeems the existing RESERVED myDiesel case without printing", () => {
            var source = new WorkflowSource();
            Guid invoiceId = source.Source.Id;
            DraftInvoice(invoiceId);
            var factory = new DieselFactory();
            factory.Results.Enqueue((operation, caseRow) =>
                Success(operation, caseRow, "RESERVED", true));
            factory.Results.Enqueue((operation, caseRow) =>
                Success(operation, caseRow, "REDEEMED", false));
            var couponService = new MyDieselCouponService(database, factory);
            var scope = new MyDieselScope(FiscalEnvironment.Test,
                "000000000", 0, "uat-fixture", "AMD-0");
            var identity = new MyDieselCouponIdentity(
                "AKIE-1108-4031-5521-0302", "111111111");
            MyDieselCouponCaseRecord coupon = couponService.Capture(
                invoiceId, identity, scope, null, null, 0.375m);
            couponService.Reserve(coupon.CouponCaseId);
            Execute(connection,
                "UPDATE dbo.Invoice SET IsPrinted=1 WHERE InvoiceId='" +
                invoiceId + "';");
            ProviderRoute provider = Route(
                InvoiceProviderCatalog.ITimologiaKey);
            InvoiceBuildRequest invoiceRequest =
                source.Source.Prepare(invoiceId, provider);
            source.Snapshot = new InvoiceWorkflowSnapshot {
                Version = 2,
                InvoiceId = invoiceId,
                Provider = provider,
                Invoice = invoiceRequest,
                PrintDestination = "unused",
                PrintFormat = "test/v1",
                PrintContent = System.Text.Encoding.UTF8.GetBytes(
                    "already printed"),
                MyDieselCouponCaseId = coupon.CouponCaseId,
                MyDieselScope = scope,
                MyDieselExciseDiscountPerLitre =
                    coupon.ExciseDiscountPerLitre,
                LegacyFiscalReplacement =
                    new LegacyFiscalEvidenceReplacement {
                        PreviousInvoiceSignature =
                            "legacy-device-signature",
                        PreviousQrCode =
                            "https://device.invalid/legacy-qr",
                        AuthorizedBy = "administrator",
                        AuthorizedUtc = System.DateTime.UtcNow,
                        Reason = "Recover RESERVED myDiesel through iTimologia"
                    }
            };
            string responseJson =
                "{\"data\":{\"ext_system_id\":\"" +
                invoiceId.ToString("N") +
                "\",\"uid\":\"UID\",\"mark\":\"400001234567890\"," +
                "\"authentication_code\":\"HASH\"," +
                "\"signature_code\":\"PROVIDER-SIGNATURE\"," +
                "\"web_view\":\"https://example.invalid/qr\"}}";
            var http = new Http(invoiceId,
                InvoiceProviderCatalog.ITimologiaKey) {
                InvoicePost = body => Reply(responseJson)
            };
            var printer = new Printer();
            var coordinator = new DieselCoordinator(couponService);
            InvoiceWorkflowService workflow = Workflow(http, printer,
                myDiesel: coordinator);
            InvoiceWorkflowResult result = workflow.Process(invoiceId,
                source, false);
            Check(result.Accepted,
                "iTimologia did not accept the recovered invoice");
            Equal("Redeemed", result.MyDieselState);
            Equal("PROVIDER-SIGNATURE",
                result.Response.InvoiceSignature);
            Equal("https://example.invalid/qr",
                result.Response.QrCodeUrl);
            Equal(1, http.Posts);
            Equal(0, printer.Calls);
            Equal(2, factory.Calls);
            MyDieselCouponCaseRecord redeemed =
                new SqlMyDieselStore(database).FindLatestByInvoice(
                    invoiceId);
            Equal(MyDieselCaseStage.Redeemed, redeemed.LocalStage);
            Equal("400001234567890", redeemed.InvoiceMark);
        });
        Test("myDiesel rejects a new coupon after the invoice is printed", () => {
            var invoice = DraftInvoice(null,true);
            var service = new MyDieselCouponService(database,new DieselFactory());
            Throws(() => service.Capture(invoice,Identity("APTY-1022-8625-7956-7356"),Scope()));
            Check(!new SqlMyDieselStore(database).CanAttachNewCoupon(invoice),"Printed invoice still accepts a new coupon.");
        });
    }

    private static Guid DraftInvoice(Guid? requestedId = null, bool printed = false)
    {
        var invoice = requestedId ?? Guid.NewGuid(); var type = Guid.NewGuid();
        Execute(connection,"INSERT dbo.InvoiceType(InvoiceTypeId,LastNumber,DefaultSeries) VALUES('" + type + "',0,'MD'); " +
            "INSERT dbo.Invoice(InvoiceId,InvoiceTypeId,Number,Series,TransactionDate,IsPrinted) VALUES('" + invoice + "','" + type + "',0,'MD','20261025'," + (printed ? "1" : "0") + ");");
        return invoice;
    }

    private static MyDieselCouponIdentity Identity(string code) { return new MyDieselCouponIdentity(code, "123456789"); }
    private static MyDieselScope Scope() { return new MyDieselScope(FiscalEnvironment.Test, "998877665", 1, "uat-fixture", "AMD-1"); }
    private static MyDieselCallResult<MyDieselCouponInfo> Unknown(MyDieselOperation operation)
    { return new MyDieselCallResult<MyDieselCouponInfo> { Operation = operation, State = MyDieselOperationState.Unknown, CommunicationError = "fixture.timeout" }; }
    private static void CancelledCouponForDateReissue()
    {
        string couponCode = "ABNT-1108-4031-5521-0302";
        var coupon = new MyDieselCouponCaseRecord {
            CouponCode = couponCode, RemoteStatus = "CANCELLED", LocalStage = MyDieselCaseStage.Final
        };
        var cancelledInfo = new MyDieselCouponInfo { Code = couponCode, CouponStatus = "CANCELLED" };
        var response = new { success = true, data = cancelledInfo };
        var responseBody = Newtonsoft.Json.JsonConvert.SerializeObject(response);
        var lookup = new MyDieselAttemptRecord {
            Operation = MyDieselOperation.Query, State = MyDieselOperationState.Succeeded,
            ResponseBody = responseBody, UpdatedUtc = DateTime.UtcNow
        };
        var attempts = new[] { lookup };
        bool canReissue = MyDieselCouponService.CanReissueWithoutCancelledCoupon(coupon, attempts);
        Check(canReissue, "Confirmed matching cancellation should allow reissue without the coupon.");

        coupon.InvoiceMark = "400001234567890";
        canReissue = MyDieselCouponService.CanReissueWithoutCancelledCoupon(coupon, attempts);
        Check(!canReissue, "A coupon with an invoice MARK cannot be discarded.");
        coupon.InvoiceMark = null;

        coupon.BlocksInvoice = true;
        canReissue = MyDieselCouponService.CanReissueWithoutCancelledCoupon(coupon, attempts);
        Check(!canReissue, "An unresolved coupon must still block reissue.");
        coupon.BlocksInvoice = false;

        lookup.State = MyDieselOperationState.Unknown;
        canReissue = MyDieselCouponService.CanReissueWithoutCancelledCoupon(coupon, attempts);
        Check(!canReissue, "An unknown lookup does not confirm cancellation.");
        lookup.State = MyDieselOperationState.Succeeded;
        coupon.RemoteStatus = "EXPIRED";
        canReissue = MyDieselCouponService.CanReissueWithoutCancelledCoupon(coupon, attempts);
        Check(!canReissue, "This reissue rule is limited to cancelled coupons.");
    }

    private static MyDieselCallResult<MyDieselCouponInfo> Success(MyDieselOperation operation, MyDieselCouponCaseRecord row, string status, bool redeemable)
    {
        return new MyDieselCallResult<MyDieselCouponInfo> { Operation = operation, State = MyDieselOperationState.Succeeded, HttpStatus = 200,
            ResponseBody = "{\"success\":true}", Data = new MyDieselCouponInfo { Code = row.CouponCode, CouponStatus = status,
                Redeemable = redeemable, CreatedAt = 1792648800, ValidUntil = 1792666800, IssuedLitres = 150m,
                FuelType = "DIESEL", FuelCode = 20, LowBalance = false } };
    }

    private sealed class DieselFactory : IMyDieselClientFactory
    {
        internal readonly Queue<Func<MyDieselOperation, MyDieselCouponCaseRecord, MyDieselCallResult<MyDieselCouponInfo>>> Results =
            new Queue<Func<MyDieselOperation, MyDieselCouponCaseRecord, MyDieselCallResult<MyDieselCouponInfo>>>();
        internal bool FailCreate; internal int Calls;
        public IMyDieselClient Create(MyDieselCouponCaseRecord couponCase)
        {
            if (FailCreate) throw new InvalidOperationException("Missing fixture credential.");
            return new DieselClient(this, couponCase);
        }
        private MyDieselCallResult<MyDieselCouponInfo> Next(MyDieselOperation operation, MyDieselCouponCaseRecord row)
        { Calls++; return Results.Dequeue()(operation, row); }
        private sealed class DieselClient : IMyDieselClient
        {
            private readonly DieselFactory owner; private readonly MyDieselCouponCaseRecord row;
            internal DieselClient(DieselFactory owner, MyDieselCouponCaseRecord row) { this.owner = owner; this.row = row; }
            public MyDieselCallResult<MyDieselCompany> GetCompany(string companyVat) { throw new NotSupportedException(); }
            public MyDieselCallResult<MyDieselFuelType[]> GetFuelTypes() { throw new NotSupportedException(); }
            public MyDieselCallResult<MyDieselCouponInfo> Query(MyDieselLookupRequest request) { return owner.Next(MyDieselOperation.Query, row); }
            public MyDieselCallResult<MyDieselCouponInfo> Redeem(MyDieselRedeemRequest request) { return owner.Next(MyDieselOperation.Redeem, row); }
            public MyDieselCallResult<MyDieselCouponInfo> Release(MyDieselLookupRequest request) { return owner.Next(MyDieselOperation.Release, row); }
            public MyDieselCallResult<MyDieselCouponInfo> ChangeBranch(MyDieselLookupRequest request) { return owner.Next(MyDieselOperation.ChangeBranch, row); }
            public void Dispose() { }
        }
    }

    private sealed class DieselCoordinator : IMyDieselRedemptionCoordinator
    {
        private readonly MyDieselCouponService service;
        internal DieselCoordinator(MyDieselCouponService service) { this.service = service; }
        public MyDieselServiceResult RedeemOrRecover(Guid couponCaseId, Guid invoiceId, string mark)
        { return service.RedeemOrRecover(couponCaseId,invoiceId,mark); }
    }
}
