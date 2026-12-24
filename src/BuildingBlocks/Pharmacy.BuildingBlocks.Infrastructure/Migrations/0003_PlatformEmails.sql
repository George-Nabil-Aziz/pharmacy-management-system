-- Outgoing e-mails. Rows are written in the transaction of the business change and sent later by a background job.
-- The body can contain a single-use link, so it is erased as soon as the e-mail is sent or given up.
CREATE TABLE platform.emails (
    id              uuid         PRIMARY KEY,
    organization_id uuid         NOT NULL,
    recipient       varchar(254) NOT NULL,
    subject         varchar(200) NOT NULL,
    body            text,
    status          varchar(20)  NOT NULL DEFAULT 'Queued' CHECK (status IN ('Queued', 'Sent', 'Failed')),
    attempts        int          NOT NULL DEFAULT 0,
    next_attempt_at timestamptz  NOT NULL,
    last_error      text,
    created_at      timestamptz  NOT NULL,
    sent_at         timestamptz,
    CONSTRAINT uq_emails_org_id UNIQUE (organization_id, id),
    CONSTRAINT ck_emails_body CHECK ((status = 'Queued') = (body IS NOT NULL))
);
CREATE INDEX ix_emails_due ON platform.emails (next_attempt_at) WHERE status = 'Queued';
