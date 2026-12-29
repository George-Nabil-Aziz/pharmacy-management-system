-- The permission of a notification about one of several kinds of documents (R-6): who loses it later no longer sees the notification.
-- Null: the permission of its type. Types with several kinds had only these three so far.
ALTER TABLE platform.notifications ADD COLUMN permission varchar(100);
UPDATE platform.notifications SET permission = CASE entity_type WHEN 'StockAdjustment' THEN 'inventory.adjustments.approve' WHEN 'WriteOff' THEN 'inventory.write-offs.approve' WHEN 'Stocktake' THEN 'inventory.stocktakes.approve' END
WHERE type = 'ADJUSTMENT_PENDING_APPROVAL';
