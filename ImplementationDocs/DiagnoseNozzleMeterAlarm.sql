-- Run on the affected station database. All queries are read-only.
-- Compare the reported alarm to the confirmed COM4 sale without assuming that
-- the event was assigned to the physical nozzle that produced the meter.
SELECT e.EventId, e.EventDate, e.NozzleId AS AlarmNozzleId, s.NozzleId AS SaleNozzleId,
       s.SalesTransactionId, s.TotalizerEnd AS SavedEnd,
       curr.Value AS MeterShown, prev.Value AS PreviousShown,
       ref.SettingValue AS AlarmNozzleReferenceNow,
       atEvent.TransactionTimeStamp AS LastSaleTimeOnAlarmNozzle,
       atEvent.TotalizerEnd AS LastSaleEndOnAlarmNozzle
FROM dbo.SalesTransaction s
JOIN dbo.SystemEvent e ON e.AlarmType=6 AND e.EventDate>='2026-11-25'
JOIN dbo.SystemEventData curr ON curr.SystemEventId=e.EventId AND curr.PropertyName='TotalVolumeCounter'
LEFT JOIN dbo.SystemEventData prev ON prev.SystemEventId=e.EventId AND prev.PropertyName='LastVolumeCounter'
LEFT JOIN dbo.DeviceSetting ref ON ref.DeviceType='Nozzle' AND ref.DeviceId=e.NozzleId AND ref.SettingKey='ReferenceTotalizer'
OUTER APPLY (SELECT TOP (1) t.TransactionTimeStamp, t.TotalizerEnd
             FROM dbo.SalesTransaction t
             WHERE t.NozzleId=e.NozzleId AND t.TransactionTimeStamp<=e.EventDate
             ORDER BY t.TransactionTimeStamp DESC,t.SalesTransactionId DESC) atEvent
WHERE s.TotalizerStart=4735554 AND s.TotalizerEnd=4737177
  AND s.TransactionTimeStamp>='2026-11-25T20:37:00' AND s.TransactionTimeStamp<'2026-11-25T20:39:00'
  AND CONVERT(nvarchar(100),curr.Value) IN ('4.737.177,00','4,737,177.00','4737177,00','4737177.00','4737177')
ORDER BY e.EventDate,e.EventId;

-- Compare EventDate (station local time) with the time the app restarted.
SELECT TOP (10) @@SERVERNAME AS ServerName, DB_NAME() AS DatabaseName,
       e.EventId, e.EventDate, e.ResolvedDate, n.NozzleId, d.DispenserNumber,
       n.OfficialNozzleNumber, n.OrderId, d.Channel, d.PhysicalAddress,
       v.CurrentAtAlarm, v.PreviousShownAtAlarm, v.DifferenceAtAlarm, v.LitresAtAlarm,
       s.SalesTransactionId AS LastSaleByTime, s.TransactionTimeStamp, s.TotalizerEnd,
       n.TotalCounter AS CurrentDatabaseMeter
FROM dbo.SystemEvent e
JOIN dbo.Nozzle n ON n.NozzleId=e.NozzleId
JOIN dbo.Dispenser d ON d.DispenserId=n.DispenserId
OUTER APPLY (SELECT TOP (1) t.SalesTransactionId, t.TransactionTimeStamp, t.TotalizerEnd
             FROM dbo.SalesTransaction t
             WHERE t.NozzleId=n.NozzleId AND t.TransactionTimeStamp<=e.EventDate
             ORDER BY t.TransactionTimeStamp DESC,t.SalesTransactionId DESC) s
OUTER APPLY (SELECT
    MAX(CASE WHEN a.PropertyName='TotalVolumeCounter' THEN CONVERT(nvarchar(100),a.Value) END) AS CurrentAtAlarm,
    MAX(CASE WHEN a.PropertyName='LastVolumeCounter' THEN CONVERT(nvarchar(100),a.Value) END) AS PreviousShownAtAlarm,
    MAX(CASE WHEN a.PropertyName='TotalDifference' THEN CONVERT(nvarchar(100),a.Value) END) AS DifferenceAtAlarm,
    MAX(CASE WHEN a.PropertyName='VolumeDifference' THEN CONVERT(nvarchar(100),a.Value) END) AS LitresAtAlarm
    FROM dbo.SystemEventData a WHERE a.SystemEventId=e.EventId) v
WHERE e.AlarmType=6
ORDER BY e.EventDate DESC,e.EventId DESC;

SELECT d.DispenserNumber, d.Channel, d.PhysicalAddress, n.NozzleId,
       n.OrderId, n.OfficialNozzleNumber, n.TotalCounter AS CurrentDatabaseMeter,
       s.SalesTransactionId AS LatestSaleId, s.TransactionTimeStamp AS LatestSaleTime,
       s.InvalidSale AS LatestSaleInvalid, s.TotalizerStart, s.TotalizerEnd,
       s.Volume AS SavedLitres, s.TotalPrice AS SavedAmount
FROM dbo.Nozzle n
JOIN dbo.Dispenser d ON d.DispenserId=n.DispenserId
OUTER APPLY (SELECT TOP (1) t.SalesTransactionId, t.TransactionTimeStamp, t.InvalidSale,
                          t.TotalizerStart, t.TotalizerEnd, t.Volume, t.TotalPrice
             FROM dbo.SalesTransaction t WHERE t.NozzleId=n.NozzleId
             ORDER BY t.TransactionTimeStamp DESC,t.SalesTransactionId DESC) s
ORDER BY d.DispenserNumber,n.OrderId,n.NozzleId;

-- Match the COM4 trace even if the transaction was assigned to a different nozzle.
-- Use station local time for SalesTransaction and raw counts for the two meters.
DECLARE @from datetime = '2026-11-25T20:33:00', @until datetime = '2026-11-25T20:43:00';
DECLARE @opening decimal(18,4) = 4735554, @closing decimal(18,4) = 4737177;
SELECT t.SalesTransactionId, t.TransactionTimeStamp, t.NozzleId, d.DispenserNumber,
       d.Channel, d.PhysicalAddress, n.OrderId, n.OfficialNozzleNumber,
       t.TotalizerStart, t.TotalizerEnd, t.Volume, t.TotalPrice, t.InvalidSale
FROM dbo.SalesTransaction t
LEFT JOIN dbo.Nozzle n ON n.NozzleId=t.NozzleId
LEFT JOIN dbo.Dispenser d ON d.DispenserId=n.DispenserId
WHERE t.TransactionTimeStamp>=@from AND t.TransactionTimeStamp<@until
ORDER BY t.TransactionTimeStamp,t.SalesTransactionId;

SELECT p.DeliveryId, p.OpenedUtc, p.ControllerId, p.Channel, p.Address, p.Nozzle,
       p.Opening, p.EndTotal, p.DisplayVolume, p.DisplayAmount, p.NeedsReview,
       t.SalesTransactionId, t.NozzleId, t.TotalizerEnd AS SavedEnd
FROM dbo.PendingDelivery p
LEFT JOIN dbo.SalesTransaction t ON t.SalesTransactionId=p.DeliveryId
WHERE p.Opening=@opening OR p.EndTotal=@closing
ORDER BY p.OpenedUtc,p.DeliveryId;
