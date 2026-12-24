-- Reports read the sales of a branch by business date (SPEC-09 §6.5).
CREATE INDEX ix_sales_branch_date ON sales.sales (organization_id, branch_id, business_date);
