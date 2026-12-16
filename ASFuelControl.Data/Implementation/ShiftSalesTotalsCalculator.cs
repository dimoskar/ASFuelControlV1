using ASFuelControl.Common.Enumerators;
using System;
using System.Collections.Generic;
using System.Linq;

namespace ASFuelControl.Data.Implementation
{
    public sealed class ShiftPaymentTotal
    {
        public PaymentTypeEnum PaymentType { get; private set; }

        public string Description { get; private set; }

        public decimal Amount { get; private set; }

        public ShiftPaymentTotal(PaymentTypeEnum paymentType, string description, decimal amount)
        {
            this.PaymentType = paymentType;
            this.Description = description;
            this.Amount = amount;
        }
    }

    public sealed class ShiftSalesTotals
    {
        public ShiftPaymentTotal[] PaymentTotals { get; private set; }

        public decimal GrandTotal { get; private set; }

        public Guid[] InvoiceIds { get; private set; }

        public ShiftSalesTotals(ShiftPaymentTotal[] paymentTotals, decimal grandTotal, Guid[] invoiceIds)
        {
            this.PaymentTotals = paymentTotals;
            this.GrandTotal = grandTotal;
            this.InvoiceIds = invoiceIds;
        }
    }

    public static class ShiftSalesTotalsCalculator
    {
        private const int QueryBatchSize = 500;

        private sealed class InvoiceLineLink
        {
            public Guid InvoiceLineId { get; set; }

            public Guid InvoiceId { get; set; }

            public decimal Amount { get; set; }
        }

        public static ShiftSalesTotals Calculate(DatabaseModel database, Shift shift)
        {
            if (database == null)
            {
                throw new ArgumentNullException("database");
            }

            if (shift == null)
            {
                throw new ArgumentNullException("shift");
            }

            Guid shiftId = shift.ShiftId;
            InvoiceLineLink[] rootLines = database.InvoiceLines
                .Where(line =>
                    line.SalesTransaction != null &&
                    line.SalesTransaction.ShiftId.HasValue &&
                    line.SalesTransaction.ShiftId.Value == shiftId &&
                    (!line.SalesTransaction.IsErrorResolving.HasValue || !line.SalesTransaction.IsErrorResolving.Value) &&
                    (!line.SalesTransaction.InvalidSale.HasValue || !line.SalesTransaction.InvalidSale.Value))
                .Select(line => new InvoiceLineLink
                {
                    InvoiceLineId = line.InvoiceLineId,
                    InvoiceId = line.InvoiceId,
                    Amount = line.TotalPrice
                })
                .ToArray();

            var ownedLines = new HashSet<Guid>();
            var pendingLines = new Queue<Guid>();
            var invoiceAmounts = new Dictionary<Guid, decimal>();
            foreach (InvoiceLineLink line in rootLines)
            {
                AddOwnedLine(line, ownedLines, pendingLines, invoiceAmounts);
            }

            AddTransformedLines(database, ownedLines, pendingLines, invoiceAmounts);
            Guid[] ownedInvoiceIds = invoiceAmounts.Keys.ToArray();
            Invoice[] invoices = LoadInvoices(database, ownedInvoiceIds);
            Dictionary<PaymentTypeEnum, decimal> amounts = CreateEmptyAmounts();

            foreach (Invoice invoice in invoices)
            {
                InvoiceType invoiceType = invoice.InvoiceType;
                if (invoiceType == null || invoiceType.HasFinancialTransactions == false)
                {
                    continue;
                }

                PaymentTypeEnum paymentType = NormalizePaymentType(invoice.PaymentType);
                decimal lineAmount = invoiceAmounts[invoice.InvoiceId];
                decimal signedAmount = GetSignedAmount(invoice, lineAmount);
                amounts[paymentType] = amounts[paymentType] + signedAmount;
            }

            ShiftPaymentTotal[] paymentTotals = CreatePaymentTotals(amounts);
            decimal grandTotal = paymentTotals.Sum(total => total.Amount);
            Guid[] invoiceIds = invoices.Select(invoice => invoice.InvoiceId).Distinct().ToArray();
            return new ShiftSalesTotals(paymentTotals, grandTotal, invoiceIds);
        }

        // A transformed line can lose its sale ID. Only an explicit line-to-line
        // link proves ownership; a shared invoice header can cover several shifts.
        private static void AddTransformedLines(DatabaseModel database, HashSet<Guid> ownedLines, Queue<Guid> pendingLines, Dictionary<Guid, decimal> invoiceAmounts)
        {
            int dependency = (int)InvoiceRelationTypeEnum.ProcessingDependency;
            while (pendingLines.Count > 0)
            {
                Guid[] parentBatch = DequeueBatch(pendingLines);
                Guid[] candidates = database.InvoiceLineRelations.Where(r => parentBatch.Contains(r.ParentLineId) && r.InvoiceRelation.RelationType != dependency).Select(r => r.ChildRelationId).Distinct().ToArray();
                for (int index = 0; index < candidates.Length; index += QueryBatchSize)
                {
                    Guid[] childBatch = candidates.Skip(index).Take(QueryBatchSize).ToArray();
                    var links = database.InvoiceLineRelations.Where(r => childBatch.Contains(r.ChildRelationId) && r.InvoiceRelation.RelationType != dependency).Select(r => new { r.ChildRelationId, r.ParentLineId }).ToArray();
                    var parentsByChild = links.ToLookup(r => r.ChildRelationId, r => r.ParentLineId);
                    var derived = database.InvoiceLines.Where(line => childBatch.Contains(line.InvoiceLineId) && line.SaleTransactionId == null).Select(line => new InvoiceLineLink { InvoiceLineId = line.InvoiceLineId, InvoiceId = line.InvoiceId, Amount = line.TotalPrice }).ToArray();
                    foreach (InvoiceLineLink line in derived)
                    {
                        // Never assign a merged line in full to two different shifts.
                        var parents = parentsByChild[line.InvoiceLineId];
                        if (parents.Any() && parents.All(ownedLines.Contains))
                        {
                            AddOwnedLine(line, ownedLines, pendingLines, invoiceAmounts);
                        }
                    }
                }
            }
        }

        private static void AddOwnedLine(InvoiceLineLink line, HashSet<Guid> ownedLines, Queue<Guid> pendingLines, Dictionary<Guid, decimal> invoiceAmounts)
        {
            if (!ownedLines.Add(line.InvoiceLineId))
            {
                return;
            }

            pendingLines.Enqueue(line.InvoiceLineId);
            decimal subtotal;
            invoiceAmounts.TryGetValue(line.InvoiceId, out subtotal);
            invoiceAmounts[line.InvoiceId] = subtotal + line.Amount;
        }

        private static Invoice[] LoadInvoices(DatabaseModel database, Guid[] allInvoiceIds)
        {
            List<Invoice> invoices = new List<Invoice>();

            for (int index = 0; index < allInvoiceIds.Length; index = index + QueryBatchSize)
            {
                Guid[] invoiceBatch = allInvoiceIds.Skip(index).Take(QueryBatchSize).ToArray();
                Invoice[] batchInvoices = database.Invoices
                    .Where(invoice => invoiceBatch.Contains(invoice.InvoiceId))
                    .ToArray();
                invoices.AddRange(batchInvoices);
            }

            return invoices.ToArray();
        }


        private static Guid[] DequeueBatch(Queue<Guid> pendingIds)
        {
            List<Guid> batch = new List<Guid>();
            while (pendingIds.Count > 0 && batch.Count < QueryBatchSize)
            {
                batch.Add(pendingIds.Dequeue());
            }

            return batch.ToArray();
        }

        private static Dictionary<PaymentTypeEnum, decimal> CreateEmptyAmounts()
        {
            Dictionary<PaymentTypeEnum, decimal> amounts = new Dictionary<PaymentTypeEnum, decimal>();
            amounts.Add(PaymentTypeEnum.Cash, 0m);
            amounts.Add(PaymentTypeEnum.Credit, 0m);
            amounts.Add(PaymentTypeEnum.CreditCard, 0m);
            amounts.Add(PaymentTypeEnum.FleetCard, 0m);
            amounts.Add(PaymentTypeEnum.IRIS, 0m);
            return amounts;
        }

        private static ShiftPaymentTotal[] CreatePaymentTotals(Dictionary<PaymentTypeEnum, decimal> amounts)
        {
            return new[]
            {
                new ShiftPaymentTotal(PaymentTypeEnum.Cash, "Μετρητά", amounts[PaymentTypeEnum.Cash]),
                new ShiftPaymentTotal(PaymentTypeEnum.Credit, "Επί πιστώσει", amounts[PaymentTypeEnum.Credit]),
                new ShiftPaymentTotal(PaymentTypeEnum.CreditCard, "Πιστωτική κάρτα", amounts[PaymentTypeEnum.CreditCard]),
                new ShiftPaymentTotal(PaymentTypeEnum.FleetCard, "Κάρτα στόλου", amounts[PaymentTypeEnum.FleetCard]),
                new ShiftPaymentTotal(PaymentTypeEnum.IRIS, "IRIS", amounts[PaymentTypeEnum.IRIS])
            };
        }

        private static PaymentTypeEnum NormalizePaymentType(int? paymentType)
        {
            if (!paymentType.HasValue || !Enum.IsDefined(typeof(PaymentTypeEnum), paymentType.Value))
            {
                return PaymentTypeEnum.Cash;
            }

            return (PaymentTypeEnum)paymentType.Value;
        }

        private static decimal GetSignedAmount(Invoice invoice, decimal amount)
        {
            InvoiceType invoiceType = invoice.InvoiceType;
            bool isCancelation = invoiceType.IsCancelation == true;
            bool isNegative = invoiceType.TransactionSign.HasValue &&
                invoiceType.TransactionSign.Value == (int)TransactionSignEnum.Negative;

            if (isCancelation || isNegative)
            {
                return -Math.Abs(amount);
            }

            return Math.Abs(amount);
        }
    }
}
