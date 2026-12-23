-- thesqlodatamcp sample database: a small, invented retail dataset (no real data).
--
-- Run it with sqlcmd (or any client that understands GO and sqlcmd variables) as a login that may create
-- databases and logins, for example:
--
--   sqlcmd -S localhost -U sa -C -b -i sample-database.sql \
--     -v SampleDatabase=GatewaySample ReaderLogin=gateway_reader ReaderPassword="<a strong password>"
--
-- ReaderPassword is substituted textually into a SQL string literal: write every single quote as two single quotes
-- in the passed value (O'Brien is passed as O''Brien). init-sample.sh next to this script performs this escaping
-- automatically.
--
-- It creates the database, two schemas, five tables, one view, a few hundred rows, and a read-only login that
-- can SELECT from schema [sales] and nothing else. [hr].[Salaries] and [sales].[AuditLog] exist on purpose: the
-- sample configuration does not include schema [hr] and excludes [sales].[AuditLog], so they never reach a client.
-- The script never drops anything; it stops if the database or the login already exists.

USE [master]
GO

CREATE DATABASE [$(SampleDatabase)];
GO

USE [$(SampleDatabase)]
GO

CREATE SCHEMA sales;
GO
CREATE SCHEMA hr;
GO

CREATE TABLE sales.Customers
(
    CustomerId int NOT NULL CONSTRAINT PK_Customers PRIMARY KEY,
    Name nvarchar(100) NOT NULL,
    CountryCode char(2) NOT NULL,
    Segment nvarchar(20) NOT NULL,
    CreatedOn date NOT NULL
);

CREATE TABLE sales.Products
(
    ProductId int NOT NULL CONSTRAINT PK_Products PRIMARY KEY,
    Sku varchar(20) NOT NULL CONSTRAINT UQ_Products_Sku UNIQUE,
    Name nvarchar(100) NOT NULL,
    Category nvarchar(50) NOT NULL,
    UnitPrice decimal(10, 2) NOT NULL
);

CREATE TABLE sales.Orders
(
    OrderId int NOT NULL CONSTRAINT PK_Orders PRIMARY KEY,
    CustomerId int NOT NULL CONSTRAINT FK_Orders_Customers FOREIGN KEY REFERENCES sales.Customers(CustomerId),
    OrderDate date NOT NULL,
    Status nvarchar(20) NOT NULL,
    Currency char(3) NOT NULL
);

CREATE TABLE sales.OrderLines
(
    OrderLineId int NOT NULL CONSTRAINT PK_OrderLines PRIMARY KEY,
    OrderId int NOT NULL CONSTRAINT FK_OrderLines_Orders FOREIGN KEY REFERENCES sales.Orders(OrderId),
    ProductId int NOT NULL CONSTRAINT FK_OrderLines_Products FOREIGN KEY REFERENCES sales.Products(ProductId),
    Quantity int NOT NULL,
    UnitPrice decimal(10, 2) NOT NULL
);

CREATE TABLE sales.AuditLog
(
    AuditId int NOT NULL CONSTRAINT PK_AuditLog PRIMARY KEY,
    Actor nvarchar(100) NOT NULL,
    Action nvarchar(100) NOT NULL
);

CREATE TABLE hr.Salaries
(
    EmployeeId int NOT NULL CONSTRAINT PK_Salaries PRIMARY KEY,
    FullName nvarchar(100) NOT NULL,
    AnnualSalary decimal(12, 2) NOT NULL
);
GO

CREATE VIEW sales.OrderSummary
AS
SELECT
    o.OrderId,
    o.CustomerId,
    o.OrderDate,
    o.Status,
    o.Currency,
    COUNT(l.OrderLineId) AS LineCount,
    SUM(l.Quantity * l.UnitPrice) AS OrderTotal
FROM sales.Orders AS o
LEFT JOIN sales.OrderLines AS l ON l.OrderId = o.OrderId
GROUP BY o.OrderId, o.CustomerId, o.OrderDate, o.Status, o.Currency;
GO

-- Deterministic seed data: 12 customers, 8 products, 60 orders, about 150 lines.
INSERT INTO sales.Customers (CustomerId, Name, CountryCode, Segment, CreatedOn)
SELECT n,
       CONCAT(N'Customer ', RIGHT(CONCAT('00', n), 2)),
       CHOOSE(n % 4 + 1, 'IT', 'DE', 'FR', 'ES'),
       CHOOSE(n % 3 + 1, N'Retail', N'Wholesale', N'Online'),
       DATEADD(DAY, n * 17, '2023-01-01')
FROM (VALUES (1),(2),(3),(4),(5),(6),(7),(8),(9),(10),(11),(12)) AS v(n);

INSERT INTO sales.Products (ProductId, Sku, Name, Category, UnitPrice)
VALUES (1, 'KB-100', N'Keyboard', N'Peripherals', 29.90),
       (2, 'MS-200', N'Mouse', N'Peripherals', 14.50),
       (3, 'MN-270', N'Monitor 27"', N'Displays', 219.00),
       (4, 'MN-320', N'Monitor 32"', N'Displays', 329.00),
       (5, 'LP-140', N'Laptop 14"', N'Computers', 899.00),
       (6, 'LP-160', N'Laptop 16"', N'Computers', 1199.00),
       (7, 'HS-010', N'Headset', N'Peripherals', 59.00),
       (8, 'DK-050', N'Docking station', N'Accessories', 129.00);

INSERT INTO sales.Orders (OrderId, CustomerId, OrderDate, Status, Currency)
SELECT n,
       n % 12 + 1,
       DATEADD(DAY, n * 5, '2024-01-01'),
       CHOOSE(n % 4 + 1, N'Shipped', N'Delivered', N'Pending', N'Cancelled'),
       'EUR'
FROM (SELECT TOP (60) ROW_NUMBER() OVER (ORDER BY (SELECT 1)) AS n FROM sys.all_objects) AS numbers;

INSERT INTO sales.OrderLines (OrderLineId, OrderId, ProductId, Quantity, UnitPrice)
SELECT (o.OrderId - 1) * 3 + k.n,
       o.OrderId,
       (o.OrderId + k.n * 3) % 8 + 1,
       (o.OrderId + k.n) % 4 + 1,
       p.UnitPrice
FROM sales.Orders AS o
CROSS JOIN (VALUES (1),(2),(3)) AS k(n)
JOIN sales.Products AS p ON p.ProductId = (o.OrderId + k.n * 3) % 8 + 1
WHERE (o.OrderId + k.n) % 5 <> 0;

INSERT INTO sales.AuditLog (AuditId, Actor, Action) VALUES (1, N'system', N'seed');
INSERT INTO hr.Salaries (EmployeeId, FullName, AnnualSalary) VALUES (1, N'Example Employee', 50000.00);
GO

-- The gateway's database identity: SELECT on schema [sales] except sales.AuditLog. It cannot read [hr], write, or run DDL.
CREATE LOGIN [$(ReaderLogin)] WITH PASSWORD = N'$(ReaderPassword)', DEFAULT_DATABASE = [$(SampleDatabase)], CHECK_POLICY = ON;
GO
CREATE USER [$(ReaderLogin)] FOR LOGIN [$(ReaderLogin)];
GO
GRANT SELECT ON SCHEMA::sales TO [$(ReaderLogin)];
GO
-- The audit table is excluded in the gateway configuration; the database refuses it too, so the exclusion is not the only barrier.
DENY SELECT ON sales.AuditLog TO [$(ReaderLogin)];
GO
