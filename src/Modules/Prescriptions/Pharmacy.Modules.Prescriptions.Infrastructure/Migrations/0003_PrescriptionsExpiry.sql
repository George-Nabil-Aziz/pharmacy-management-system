-- For the expiry job: prescriptions that can still expire, by their last valid day (US-08-11).
CREATE INDEX ix_prescriptions_open ON prescriptions.prescriptions (organization_id, branch_id, expires_on)
    WHERE status IN ('Draft', 'PendingVerification', 'Verified', 'PartiallyDispensed');
