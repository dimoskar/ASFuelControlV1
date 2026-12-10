using System;
using System.Linq;
using System.Collections.Generic;
using Telerik.OpenAccess.Metadata.Fluent;
using Telerik.OpenAccess.Metadata.Fluent.Advanced;

namespace ASFuelControl.Data
{
    public partial class TankFilling
    {
        private Guid? sourceInvoiceLineId;
        public Guid? SourceInvoiceLineId
        {
            get { return sourceInvoiceLineId; }
            set { sourceInvoiceLineId = value; }
        }

        private InvoiceLine sourceInvoiceLine;

        public virtual InvoiceLine SourceInvoiceLine
        {
            get
            {
                return sourceInvoiceLine;
            }
            set
            {
                sourceInvoiceLine = value;
            }
        }

        public InvoiceLine GetDeliveryLine()
        {
            if (!SourceInvoiceLineId.HasValue)
                return InvoiceLines.FirstOrDefault();
            var db = (DatabaseModel)DatabaseModel.GetContext(this);
            return db.InvoiceLines.Single(l => l.InvoiceLineId == SourceInvoiceLineId.Value);
        }

        public object GetDeliveryReportSource(object legacySource)
        {
            if (!SourceInvoiceLineId.HasValue)
                return legacySource;
            var line = GetDeliveryLine();
            return new[] { new TankFillingReportRow { TankFilling = this, Invoice = line.Invoice, TankFillingId = TankFillingId } };
        }
        private Guid? recoveryOperationId;

        public Guid? OperationId
        {
            get
            {
                return recoveryOperationId;
            }
            set
            {
                recoveryOperationId = value;
            }
        }
    }

    public sealed class TankFillingReportRow
    {
        public TankFilling TankFilling { get; set; }
        public Invoice Invoice { get; set; }
        public Guid TankFillingId { get; set; }
    }

    public partial class InvoiceLine
    {
        private Guid? deliveryGroupId;
        private IList<TankFilling> groupedTankFillings = new List<TankFilling>();

        public virtual IList<TankFilling> GroupedTankFillings
        {
            get
            {
                return groupedTankFillings;
            }
            set
            {
                groupedTankFillings = value;
            }
        }

        public Guid? DeliveryGroupId
        {
            get { return deliveryGroupId; }
            set { deliveryGroupId = value; }
        }
    }

    public partial class DatabaseModelMetadataSource
    {
        partial void OnPrepareTankFillingConfigurations(MappingConfiguration<TankFilling> configuration)
        {
            configuration.HasProperty(f => f.OperationId).ToColumn("OperationId").HasFieldName("recoveryOperationId").HasColumnType("uniqueidentifier").IsNullable();
            configuration.HasProperty(f => f.SourceInvoiceLineId).ToColumn("SourceInvoiceLineId").HasFieldName("sourceInvoiceLineId").HasColumnType("uniqueidentifier").IsNullable();
            configuration.HasAssociation<InvoiceLine>(f => f.SourceInvoiceLine).HasFieldName("sourceInvoiceLine").WithOpposite(l => l.GroupedTankFillings).HasConstraint((f, l) => f.SourceInvoiceLineId == l.InvoiceLineId);
        }

        partial void OnPrepareInvoiceLineConfigurations(MappingConfiguration<InvoiceLine> configuration)
        {
            configuration.HasProperty(l => l.DeliveryGroupId).ToColumn("DeliveryGroupId").HasFieldName("deliveryGroupId").HasColumnType("uniqueidentifier").IsNullable();
            configuration.HasAssociation<TankFilling>(l => l.GroupedTankFillings).HasFieldName("groupedTankFillings").WithOpposite(f => f.SourceInvoiceLine).HasConstraint((l, f) => l.InvoiceLineId == f.SourceInvoiceLineId);
        }
    }

    public partial class DatabaseModel
    {
        public TankFilling FindFillingForOperation(Common.Sales.TankFillingData operation)
        {
            Guid id = operation.OperationId;
            if (id == Guid.Empty)
                throw new ArgumentException("A filling operation ID is required.");

            var line = operation.InvoiceLineId == Guid.Empty ? null : InvoiceLines.Where(l => l.InvoiceLineId == operation.InvoiceLineId).Select(l => new { l.TankId, l.TankFillingId }).SingleOrDefault();
            if (line != null && line.TankId.HasValue && line.TankId != operation.TankId)
                throw new InvalidOperationException("The invoice line belongs to a different tank.");

            Guid? linkedId = line == null ? null : line.TankFillingId;
            var matches = TankFillings.Where(f => f.OperationId == id || f.TankFillingId == id || f.TankFillingId == linkedId).Take(2).ToList();
            if (matches.Count > 1)
                throw new InvalidOperationException("The operation and its invoice line identify different tank fillings.");
            if (matches.Count == 1)
            {
                var match = matches[0];
                if (match.TankId != operation.TankId || (match.OperationId.HasValue && match.OperationId != id) ||
                    (line != null && linkedId != match.TankFillingId))
                    throw new InvalidOperationException("The saved filling conflicts with the tank operation or its invoice line.");
                return match;
            }
            if (linkedId.HasValue)
                throw new InvalidOperationException("The invoice line references a missing tank filling.");

            // Older versions could save a generated filling ID without an invoice.
            // Proximity can identify an ambiguity, but cannot prove ownership.
            var unidentified = TankFillings.Where(f => f.OperationId == null && f.TankId == operation.TankId);
            if (operation.DeliveryStarted.Year >= 2000)
            {
                DateTime earliest = operation.DeliveryStarted.AddSeconds(-1);
                DateTime latest = operation.DeliveryStarted.AddSeconds(1);
                unidentified = unidentified.Where(f => f.TransactionTime >= earliest && f.TransactionTime <= latest);
            }
            var candidate = unidentified.Select(f => (Guid?)f.TankFillingId).FirstOrDefault();
            if (candidate.HasValue)
            {
                string message = string.Format("Review legacy tank filling {0} before completing operation {1}. Its identity could not be verified.", candidate, id);
                throw new InvalidOperationException(message);
            }
            return null;
        }
    }
}
