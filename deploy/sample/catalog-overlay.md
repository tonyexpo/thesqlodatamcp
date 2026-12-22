---
catalogVersion: "1.0"
name: Sample retail catalog
description: Internal notes for administrators. Never returned to data clients.
publicGuide: |
  Customers place orders; every order has lines for products.
  Use `OrderSummary` for totals per order, `OrderLines` for product-level analysis.
  Order statuses are Shipped, Delivered, Pending and Cancelled. Amounts are in the order currency (EUR).
entities:
  - source: sales.Customers
    displayName: Customers
    description: One row per customer account.
    aliases: [clients, accounts]
    fields:
      CountryCode:
        displayName: Country
        description: ISO 3166-1 alpha-2 country code of the customer.
      Segment:
        description: Commercial segment (Retail, Wholesale or Online).
  - source: sales.Products
    displayName: Products
    description: The product catalogue with the current list price.
    aliases: [items, articles]
  - source: sales.Orders
    displayName: Orders
    description: One row per customer order.
    fields:
      Status:
        description: Shipped, Delivered, Pending or Cancelled.
  - source: sales.OrderLines
    displayName: Order lines
    description: One row per product on an order; UnitPrice is the price charged on that line.
  - source: sales.OrderSummary
    displayName: Order summary
    description: One row per order with its line count and total (Quantity x UnitPrice).
    odata:
      enabled: true
      key: [OrderId]
---
# Sample retail catalog

This Markdown section is administrator documentation. It is stored with the catalog revision (the backoffice does not
display it) and is never sent to AI clients and never becomes part of a tool description. The text a client
may read is `publicGuide` in the header above.
