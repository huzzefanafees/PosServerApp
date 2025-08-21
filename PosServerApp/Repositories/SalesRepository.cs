using Microsoft.Data.SqlClient;
using PosServerApp.Data;
using PosServerApp.Models;

namespace PosServerApp.Repositories
{
    public class SalesRepository : ISalesRepository
    {
        private readonly IDbConnectionFactory _db;

        public SalesRepository(IDbConnectionFactory db) => _db = db;

        public async Task<long> CreateSaleAsync(SaleDto sale, int createdByUserId, CancellationToken ct = default)
        {
            // Force cast to SqlConnection
            await using var conn = (SqlConnection)_db.CreateConnection();
            await conn.OpenAsync(ct);

            // Use SqlTransaction
            await using var tx = (SqlTransaction)await conn.BeginTransactionAsync(ct);

            try
            {
                // ------------------- Insert Sale -------------------
                const string insertSaleSql = @"
INSERT INTO dbo.Sales
(SaleReference, SessionId, RegisterId, CustomerId, SaleDate, SubTotal, DiscountAmount, TaxAmount, TotalAmount, CreatedAt, CreatedBy)
VALUES (@SaleReference, @SessionId, @RegisterId, @CustomerId, @SaleDate, @SubTotal, @DiscountAmount, @TaxAmount, @TotalAmount, SYSUTCDATETIME(), @CreatedBy);
SELECT CAST(SCOPE_IDENTITY() as BIGINT);";

                long saleId;
                await using (var cmd = new SqlCommand(insertSaleSql, conn, tx))
                {
                    cmd.Parameters.AddWithValue("@SaleReference", (object?)sale.SaleReference ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@SessionId", (object?)sale.SessionId ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@RegisterId", (object?)sale.RegisterId ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@CustomerId", (object?)sale.CustomerId ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@SaleDate", sale.SaleDate);
                    cmd.Parameters.AddWithValue("@SubTotal", sale.SubTotal);
                    cmd.Parameters.AddWithValue("@DiscountAmount", sale.DiscountAmount);
                    cmd.Parameters.AddWithValue("@TaxAmount", sale.TaxAmount);
                    cmd.Parameters.AddWithValue("@TotalAmount", sale.TotalAmount);
                    cmd.Parameters.AddWithValue("@CreatedBy", createdByUserId);

                    var res = await cmd.ExecuteScalarAsync(ct);
                    saleId = Convert.ToInt64(res);
                }

                // ------------------- Insert SaleLines -------------------
                const string insertLineSql = @"
INSERT INTO dbo.SaleLines
(SaleId, ProductId, Quantity, UnitPrice, LineDiscountAmount, LineTaxAmount, LineTotal, UnitCost, WarehouseId, Notes)
VALUES
(@SaleId, @ProductId, @Quantity, @UnitPrice, @LineDiscountAmount, @LineTaxAmount, @LineTotal, @UnitCost, @WarehouseId, NULL);
SELECT CAST(SCOPE_IDENTITY() as BIGINT);";

                foreach (var line in sale.Lines)
                {
                    await using var lcmd = new SqlCommand(insertLineSql, conn, tx);
                    lcmd.Parameters.AddWithValue("@SaleId", saleId);
                    lcmd.Parameters.AddWithValue("@ProductId", line.ProductId);
                    lcmd.Parameters.AddWithValue("@Quantity", line.Quantity);
                    lcmd.Parameters.AddWithValue("@UnitPrice", line.UnitPrice);
                    lcmd.Parameters.AddWithValue("@LineDiscountAmount", line.LineDiscountAmount);
                    lcmd.Parameters.AddWithValue("@LineTaxAmount", line.LineTaxAmount);

                    var lineTotal = (line.Quantity * line.UnitPrice) - line.LineDiscountAmount + line.LineTaxAmount;
                    lcmd.Parameters.AddWithValue("@LineTotal", lineTotal);
                    lcmd.Parameters.AddWithValue("@UnitCost", (object?)line.UnitCost ?? DBNull.Value);
                    lcmd.Parameters.AddWithValue("@WarehouseId", 1);

                    var lid = await lcmd.ExecuteScalarAsync(ct);
                    var saleLineId = Convert.ToInt64(lid);

                    // ------------------- Stock Movement -------------------
                    const string insertMovementSql = @"
INSERT INTO dbo.StockMovements 
(MovementType, ReferenceId, ProductId, WarehouseId, Quantity, UnitCost, TotalValue, OccurredAt, CreatedBy)
VALUES (@MovementType, @ReferenceId, @ProductId, @WarehouseId, @Quantity, @UnitCost, @TotalValue, SYSUTCDATETIME(), @CreatedBy);";

                    await using (var mcmd = new SqlCommand(insertMovementSql, conn, tx))
                    {
                        mcmd.Parameters.AddWithValue("@MovementType", "Sale");
                        mcmd.Parameters.AddWithValue("@ReferenceId", saleId.ToString());
                        mcmd.Parameters.AddWithValue("@ProductId", line.ProductId);
                        mcmd.Parameters.AddWithValue("@WarehouseId", 1);
                        mcmd.Parameters.AddWithValue("@Quantity", -Math.Abs(line.Quantity));
                        mcmd.Parameters.AddWithValue("@UnitCost", (object?)line.UnitCost ?? DBNull.Value);
                        mcmd.Parameters.AddWithValue("@TotalValue", (object?)(line.UnitCost.HasValue ? line.UnitCost.Value * line.Quantity : (decimal?)null) ?? DBNull.Value);
                        mcmd.Parameters.AddWithValue("@CreatedBy", createdByUserId);

                        await mcmd.ExecuteNonQueryAsync(ct);
                    }

                    // ------------------- Update Stock Balances -------------------
                    const string updateBalanceSql = @"
UPDATE dbo.StockBalances
SET QuantityOnHand = QuantityOnHand - @Qty, LastUpdatedAt = SYSUTCDATETIME(), LastUpdatedBy = @UpdatedBy
WHERE ProductId = @ProductId 
  AND (WarehouseId = @WarehouseId OR (@WarehouseId IS NULL AND WarehouseId = (SELECT TOP 1 WarehouseId FROM dbo.Warehouses WHERE IsMain = 1)));";

                    await using var ub = new SqlCommand(updateBalanceSql, conn, tx);
                    ub.Parameters.AddWithValue("@Qty", line.Quantity);
                    ub.Parameters.AddWithValue("@ProductId", line.ProductId);
                    ub.Parameters.AddWithValue("@WarehouseId", 1);
                    ub.Parameters.AddWithValue("@UpdatedBy", createdByUserId);

                    var rows = await ub.ExecuteNonQueryAsync(ct);

                    if (rows == 0)
                    {
                        const string insertBalanceSql = @"
INSERT INTO dbo.StockBalances 
(ProductId, WarehouseId, QuantityOnHand, QuantityReserved, LastUpdatedAt, LastUpdatedBy)
VALUES (@ProductId, @WarehouseId, -@Qty, 0, SYSUTCDATETIME(), @UpdatedBy);";

                        await using var ib = new SqlCommand(insertBalanceSql, conn, tx);
                        ib.Parameters.AddWithValue("@ProductId", line.ProductId);
                        ib.Parameters.AddWithValue("@WarehouseId", 1);
                        ib.Parameters.AddWithValue("@Qty", line.Quantity);
                        ib.Parameters.AddWithValue("@UpdatedBy", createdByUserId);

                        await ib.ExecuteNonQueryAsync(ct);
                    }
                }

                // ------------------- Payments (Cash-Only) -------------------
                const string insertPaymentSql = @"
INSERT INTO dbo.Payments 
(SaleId, PaymentDate, PaymentMethodId, Amount, CardRef, PaymentProvider, CreatedBy)
VALUES (@SaleId, SYSUTCDATETIME(), @PaymentMethodId, @Amount, @CardRef, @PaymentProvider, @CreatedBy);";

                foreach (var pay in sale.Payments)
                {
                    await using var pc = new SqlCommand(insertPaymentSql, conn, tx);
                    pc.Parameters.AddWithValue("@SaleId", saleId);
                    pc.Parameters.AddWithValue("@PaymentMethodId", pay.PaymentMethodId);
                    pc.Parameters.AddWithValue("@Amount", pay.Amount);
                    pc.Parameters.AddWithValue("@CardRef", (object?)pay.CardRef ?? DBNull.Value);
                    pc.Parameters.AddWithValue("@PaymentProvider", (object?)pay.PaymentProvider ?? DBNull.Value);
                    pc.Parameters.AddWithValue("@CreatedBy", createdByUserId);

                    await pc.ExecuteNonQueryAsync(ct);
                }

                await tx.CommitAsync(ct);
                return saleId;
            }
            catch
            {
                try { await tx.RollbackAsync(ct); } catch { }
                throw;
            }
        }

        // ------------------- Products -------------------

        public async Task<List<Product>> GetProductsAsync()
        {
            var products = new List<Product>();
            await using var conn = (SqlConnection)_db.CreateConnection();
            await conn.OpenAsync();

            var cmd = new SqlCommand("SELECT * FROM Products", conn);
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                products.Add(new Product
                {
                    ProductId = reader.GetInt32(reader.GetOrdinal("ProductId")),
                    SKU = reader.GetString(reader.GetOrdinal("SKU")),
                    Barcode = reader.GetString(reader.GetOrdinal("Barcode")),
                    Name = reader.GetString(reader.GetOrdinal("Name")),
                    Unit = reader.GetString(reader.GetOrdinal("Unit")),
                    RetailPrice = reader.GetDecimal(reader.GetOrdinal("RetailPrice")),
                    StandardCost = reader.GetDecimal(reader.GetOrdinal("StandardCost")),
                    IsActive = reader.GetBoolean(reader.GetOrdinal("IsActive"))
                });
            }
            return products;
        }

        public async Task<int> AddProductAsync(Product product)
        {
            await using var conn = (SqlConnection)_db.CreateConnection();
            await conn.OpenAsync();

            var cmd = new SqlCommand(@"
            INSERT INTO Products (SKU, Barcode, Name, Unit, RetailPrice, StandardCost, IsActive) 
            VALUES (@SKU, @Barcode, @Name, @Unit, @RetailPrice, @StandardCost, 1);
            SELECT CAST(SCOPE_IDENTITY() AS int);", conn);

            cmd.Parameters.AddWithValue("@SKU", product.SKU);
            cmd.Parameters.AddWithValue("@Barcode", product.Barcode ?? "");
            cmd.Parameters.AddWithValue("@Name", product.Name);
            cmd.Parameters.AddWithValue("@Unit", product.Unit);
            cmd.Parameters.AddWithValue("@RetailPrice", product.RetailPrice);
            cmd.Parameters.AddWithValue("@StandardCost", product.StandardCost);

            var newProductId = Convert.ToInt32(await cmd.ExecuteScalarAsync());

            // Insert initial stock = 0 for all warehouses
            var sqlStock = @"
            INSERT INTO StockBalances (ProductId, WarehouseId, QuantityOnHand, QuantityReserved, LastUpdatedAt)
            VALUES (@ProductId, 1, 0, 0, SYSUTCDATETIME())";

            using var cmdStock = new SqlCommand(sqlStock, conn);
            cmdStock.Parameters.AddWithValue("@ProductId", newProductId);
            await cmdStock.ExecuteNonQueryAsync();

            return newProductId;
        }


        public async Task UpdateProductAsync(Product product)
        {
            await using var conn = (SqlConnection)_db.CreateConnection();
            await conn.OpenAsync();

            var cmd = new SqlCommand(@"
                UPDATE Products SET
                    SKU = @SKU,
                    Barcode = @Barcode,
                    Name = @Name,
                    Unit = @Unit,
                    RetailPrice = @RetailPrice,
                    StandardCost = @StandardCost,
                    IsActive = @IsActive
                WHERE ProductId = @ProductId", conn);

            cmd.Parameters.AddWithValue("@SKU", product.SKU);
            cmd.Parameters.AddWithValue("@Barcode", product.Barcode ?? "");
            cmd.Parameters.AddWithValue("@Name", product.Name);
            cmd.Parameters.AddWithValue("@Unit", product.Unit);
            cmd.Parameters.AddWithValue("@RetailPrice", product.RetailPrice);
            cmd.Parameters.AddWithValue("@StandardCost", product.StandardCost);
            cmd.Parameters.AddWithValue("@IsActive", product.IsActive);
            cmd.Parameters.AddWithValue("@ProductId", product.ProductId);

            await cmd.ExecuteNonQueryAsync();
        }


        public async Task DeleteProductAsync(int productId)
        {
            await using var conn = (SqlConnection)_db.CreateConnection();
            await conn.OpenAsync();

            var cmd = new SqlCommand("DELETE FROM Products WHERE ProductId=@id", conn);
            cmd.Parameters.AddWithValue("@id", productId);
            await cmd.ExecuteNonQueryAsync();
        }


        public async Task<List<StockViewModel>> GetStockAsync()
        {
            var result = new List<StockViewModel>();

            await using var conn = (SqlConnection)_db.CreateConnection();
            await conn.OpenAsync();

            var sql = @"
                SELECT 
            p.Name AS ProductName,
            p.SKU,
            w.Name AS WarehouseName,
            s.QuantityOnHand
        FROM StockBalances s
        INNER JOIN Products p ON s.ProductId = p.ProductId
        INNER JOIN Warehouses w ON s.WarehouseId = w.WarehouseId";

            using var cmd = new SqlCommand(sql, conn);
            using var reader = await cmd.ExecuteReaderAsync();

            while (await reader.ReadAsync())
            {
                result.Add(new StockViewModel
                {
                    ProductName = reader["ProductName"].ToString()!,
                    SKU = reader["SKU"].ToString()!,
                    WarehouseName = reader["WarehouseName"].ToString()!,
                    QuantityOnHand = Convert.ToInt32(reader["QuantityOnHand"])
                });
            }

            return result;
        }

        public async Task<List<SaleHistory>> GetSalesHistoryAsync(DateTime? fromDate = null, DateTime? toDate = null)
        {
            var sales = new List<SaleHistory>();

            await using var conn = (SqlConnection)_db.CreateConnection();
            await conn.OpenAsync();

            var sql = @"
        SELECT SaleId, SaleDate, TotalAmount
        FROM Sales
        WHERE (@FromDate IS NULL OR SaleDate >= @FromDate)
          AND (@ToDate IS NULL OR SaleDate <= @ToDate)
        ORDER BY SaleDate DESC;";

            using var cmd = new SqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("@FromDate", (object?)fromDate ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@ToDate", (object?)toDate ?? DBNull.Value);

            using var reader = await cmd.ExecuteReaderAsync();

            while (await reader.ReadAsync())
            {
                sales.Add(new SaleHistory
                {
                    SaleId = Convert.ToInt32(reader.GetInt64(reader.GetOrdinal("SaleId"))),
                    SaleDate = reader.GetDateTime(reader.GetOrdinal("SaleDate")),
                    TotalAmount = reader.GetDecimal(reader.GetOrdinal("TotalAmount")),
                    PaymentMethod = "Cash" // temporary placeholder
                });
            }

            return sales;
        }




    }
}
