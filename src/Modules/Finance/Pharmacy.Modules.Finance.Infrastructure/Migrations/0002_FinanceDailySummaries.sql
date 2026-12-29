-- The figures of each branch and business date, calculated from the documents by the same queries as the reports (US-09-02). Only
-- DailySummaries writes them; a day without any document has no row.
CREATE TABLE finance.daily_branch_summaries (
    organization_id          uuid          NOT NULL,
    branch_id                uuid          NOT NULL,
    business_date            date          NOT NULL,
    sale_count               integer       NOT NULL,
    gross_sales              numeric(19,2) NOT NULL,
    discounts                numeric(19,2) NOT NULL,
    sales_returns            numeric(19,2) NOT NULL,
    tax_on_sales             numeric(19,2) NOT NULL,
    tax_reversed             numeric(19,2) NOT NULL,
    cogs_sold                numeric(19,2) NOT NULL,
    cogs_restocked           numeric(19,2) NOT NULL,
    return_loss              numeric(19,2) NOT NULL,
    write_off_loss           numeric(19,2) NOT NULL,
    stocktake_variance_value numeric(19,2) NOT NULL,
    expenses                 numeric(19,2) NOT NULL,
    void_count               integer       NOT NULL,
    voided_amount            numeric(19,2) NOT NULL,
    return_count             integer       NOT NULL,
    supplier_payments        numeric(19,2) NOT NULL,
    purchases                numeric(19,2) NOT NULL,
    supplier_returns         numeric(19,2) NOT NULL,
    cash_variance_total      numeric(19,2) NOT NULL,
    cash_received            numeric(19,2) NOT NULL,
    cash_refunded            numeric(19,2) NOT NULL,
    card_received            numeric(19,2) NOT NULL,
    card_refunded            numeric(19,2) NOT NULL,
    net_sales                numeric(19,2) GENERATED ALWAYS AS (gross_sales - discounts - sales_returns) STORED,
    cogs                     numeric(19,2) GENERATED ALWAYS AS (cogs_sold - cogs_restocked) STORED,
    gross_profit             numeric(19,2) GENERATED ALWAYS AS (gross_sales - discounts - sales_returns - cogs_sold + cogs_restocked) STORED,
    version                  integer       NOT NULL DEFAULT 1, -- counts the changes of the figures
    last_recomputed_at       timestamptz   NOT NULL,           -- of the last change
    PRIMARY KEY (organization_id, branch_id, business_date),
    FOREIGN KEY (organization_id, branch_id) REFERENCES org.branches (organization_id, id)
);

-- How far the documents of a branch have been looked at.
CREATE TABLE finance.daily_summary_progress (
    organization_id  uuid        NOT NULL,
    branch_id        uuid        NOT NULL,
    updated_until    timestamptz NOT NULL,
    last_night_check date,
    PRIMARY KEY (organization_id, branch_id),
    FOREIGN KEY (organization_id, branch_id) REFERENCES org.branches (organization_id, id)
);

-- What the nightly check found and corrected. The metric is a figure of the summary, or a rule such as RC-03 that does not hold.
CREATE TABLE finance.daily_summary_differences (
    id              uuid          PRIMARY KEY,
    organization_id uuid          NOT NULL,
    branch_id       uuid          NOT NULL,
    business_date   date          NOT NULL,
    metric          varchar(40)   NOT NULL,
    stored          numeric(19,2) NOT NULL,
    calculated      numeric(19,2) NOT NULL,
    found_at        timestamptz   NOT NULL,
    CONSTRAINT uq_daily_summary_differences_org_id UNIQUE (organization_id, id),
    FOREIGN KEY (organization_id, branch_id) REFERENCES org.branches (organization_id, id)
);
CREATE INDEX ix_daily_summary_differences_branch ON finance.daily_summary_differences (organization_id, branch_id, found_at DESC);

CREATE TABLE finance.daily_summary_rebuilds (
    id                uuid         PRIMARY KEY,
    organization_id   uuid         NOT NULL,
    branch_id         uuid         NOT NULL,
    from_date         date         NOT NULL,
    to_date           date         NOT NULL,
    status            varchar(16)  NOT NULL DEFAULT 'Queued' CHECK (status IN ('Queued', 'Running', 'Completed', 'Failed')),
    changed_days      integer,
    requested_at      timestamptz  NOT NULL,
    requested_by      uuid         NOT NULL,
    requested_by_name varchar(200) NOT NULL,
    completed_at      timestamptz,
    CONSTRAINT uq_daily_summary_rebuilds_org_id UNIQUE (organization_id, id),
    CONSTRAINT ck_daily_summary_rebuilds_dates CHECK (from_date <= to_date),
    CONSTRAINT ck_daily_summary_rebuilds_completed CHECK ((status = 'Completed') = (changed_days IS NOT NULL)),
    FOREIGN KEY (organization_id, branch_id) REFERENCES org.branches (organization_id, id),
    FOREIGN KEY (organization_id, requested_by) REFERENCES identity.users (organization_id, id)
);
-- One at a time for a branch, also for two requests at once.
CREATE UNIQUE INDEX uq_daily_summary_rebuilds_open ON finance.daily_summary_rebuilds (organization_id, branch_id) WHERE status IN ('Queued', 'Running');
