-- Sample T-SQL migration script for testing `sqlguard scan samples`
CREATE NONCLUSTERED INDEX IX_Invoices_IssuedAt ON dbo.Invoices (IssuedAtUtc);

ALTER TABLE dbo.Invoices ALTER COLUMN TotalAmount DECIMAL(18, 4) NOT NULL;
