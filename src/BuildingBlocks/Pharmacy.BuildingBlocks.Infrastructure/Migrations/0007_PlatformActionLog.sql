-- Every request of a signed-in user that may change something (US-10-06). An operational log, not an audit record: it is written a moment
-- later in batches, and whole months are dropped after 180 days.
CREATE TABLE platform.api_action_logs (
    id              uuid         NOT NULL,
    occurred_at     timestamptz  NOT NULL,
    organization_id uuid         NOT NULL,
    branch_id       uuid,                      -- of the route, when it is a branch of the organization
    user_id         uuid         NOT NULL,
    method          varchar(10)  NOT NULL,
    route_template  varchar(300) NOT NULL,     -- never the address itself, which has ids and search texts
    status_code     smallint     NOT NULL,
    duration_ms     int          NOT NULL,
    correlation_id  varchar(100) NOT NULL,
    ip_address      inet,
    user_agent      varchar(512),
    PRIMARY KEY (occurred_at, id)
) PARTITION BY RANGE (occurred_at);
CREATE INDEX ix_api_action_logs_org ON platform.api_action_logs (organization_id, occurred_at DESC, id DESC);
CREATE INDEX ix_api_action_logs_user ON platform.api_action_logs (organization_id, user_id, occurred_at DESC, id DESC);

-- Creates the partition of the (UTC) month of a moment when it is missing. Two callers at once: the second one waits and finds it.
CREATE FUNCTION platform.ensure_action_log_month(moment timestamptz) RETURNS void AS $$
DECLARE
    month date := date_trunc('month', moment AT TIME ZONE 'UTC')::date;
BEGIN
    PERFORM pg_advisory_xact_lock(7290132);
    EXECUTE format('CREATE TABLE IF NOT EXISTS platform.%I PARTITION OF platform.api_action_logs FOR VALUES FROM (%L) TO (%L)',
        'api_action_logs_' || to_char(month, 'YYYY_MM'), month::text || ' 00:00:00+00', (month + interval '1 month')::date::text || ' 00:00:00+00');
END;
$$ LANGUAGE plpgsql;

SELECT platform.ensure_action_log_month(now()), platform.ensure_action_log_month(now() + interval '1 month');
