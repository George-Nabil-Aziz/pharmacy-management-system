-- The copy of the patient name on a sale is replaced when the patient is anonymized (US-07-17). This is the only other change that
-- a completed sale allows, also when it is voided or returned.
CREATE FUNCTION sales.only_status_or_anonymized() RETURNS trigger AS $$
BEGIN
    IF TG_OP = 'UPDATE' AND to_jsonb(NEW) - TG_ARGV = to_jsonb(OLD) - TG_ARGV THEN
        RETURN NEW;
    END IF;
    IF TG_OP = 'UPDATE' AND NEW.patient_name = 'Anonymized patient' AND to_jsonb(NEW) - 'patient_name' = to_jsonb(OLD) - 'patient_name' THEN
        RETURN NEW;
    END IF;
    RAISE EXCEPTION '%.% is immutable (% is not allowed)', TG_TABLE_SCHEMA, TG_TABLE_NAME, TG_OP USING ERRCODE = 'restrict_violation';
END;
$$ LANGUAGE plpgsql;

DROP TRIGGER sales_immutable ON sales.sales;
CREATE TRIGGER sales_immutable BEFORE UPDATE OR DELETE ON sales.sales
    FOR EACH ROW EXECUTE FUNCTION sales.only_status_or_anonymized('status', 'voided_at', 'voided_by_user_id', 'void_reason');
DROP TRIGGER sales_final ON sales.sales;
CREATE TRIGGER sales_final BEFORE UPDATE ON sales.sales
    FOR EACH ROW WHEN (OLD.status IN ('Voided', 'Returned') AND to_jsonb(NEW) - 'patient_name' IS DISTINCT FROM to_jsonb(OLD) - 'patient_name') EXECUTE FUNCTION sales.append_only();
