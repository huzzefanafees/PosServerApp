using Microsoft.Data.SqlClient;
using PosServerApp.Data;
using PosServerApp.Models;
using System.Data;

namespace PosServerApp.Repositories
{
    public class SalesRepository : ISalesRepository
    {
        private readonly IDbConnectionFactory _db;

        public SalesRepository(IDbConnectionFactory db) => _db = db;

        // --- Validation method ---
        private async Task ValidateSale(SaleDto sale, SqlConnection conn, SqlTransaction tx, CancellationToken ct)
        {
            if (sale.Lines == null || !sale.Lines.Any())
                throw new InvalidOperationException("Cart is empty.");
            if (sale.Lines.Any(l => l.Quantity <= 0))
                throw new InvalidOperationException("Quantity must be greater than zero.");
            if (sale.Lines.Any(l => l.UnitPrice < 0))
                throw new InvalidOperationException("Unit price cannot be negative.");
            if (sale.SubTotal < 0 || sale.TotalAmount < 0)
                throw new InvalidOperationException("Totals cannot be negative.");
            if (Math.Round(sale.SubTotal, 2) != Math.Round(sale.Lines.Sum(l => l.Quantity * l.UnitPrice), 2))
                throw new InvalidOperationException("Subtotal does not match line totals.");
            if (Math.Round(sale.TotalAmount, 2) != Math.Round(sale.SubTotal - sale.DiscountAmount + sale.TaxAmount, 2))
                throw new InvalidOperationException("Total does not match subtotal, discount, and tax.");

            // Policy A: Block sale if stock < requested
            foreach (var line in sale.Lines)
            {
                var checkStockCmd = new SqlCommand(
                    "SELECT QuantityOnHand FROM dbo.StockBalances WHERE ProductId=@pid AND WarehouseId=@wid;",
                    conn, tx);
                checkStockCmd.Parameters.AddWithValue("@pid", line.ProductId);
                checkStockCmd.Parameters.AddWithValue("@wid", sale.WarehouseId);
                var stockObj = await checkStockCmd.ExecuteScalarAsync(ct);
                int stock = stockObj != null && stockObj != DBNull.Value ? Convert.ToInt32(stockObj) : 0;
                if (line.Quantity > stock)
                    throw new InvalidOperationException($"Insufficient stock for product ID {line.ProductId}. Requested: {line.Quantity}, Available: {stock}");
            }
        }

        public async Task<long> CreateSaleAsync(SaleDto sale, int createdByUserId, CancellationToken ct = default)
        {
            await using var conn = (SqlConnection)_db.CreateConnection();
            await conn.OpenAsync(ct);
            await using var tx = (SqlTransaction)await conn.BeginTransactionAsync(ct);

            try
            {
                // --- Validate sale before proceeding ---
                await ValidateSale(sale, conn, tx, ct);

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
                    int warehouseId = sale.WarehouseId;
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
                    lcmd.Parameters.AddWithValue("@WarehouseId", warehouseId);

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
                        mcmd.Parameters.AddWithValue("@WarehouseId", warehouseId);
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
                    ub.Parameters.AddWithValue("@WarehouseId", warehouseId);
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
                        ib.Parameters.AddWithValue("@WarehouseId", warehouseId);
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

        public async Task<int> AddProductAsync(Product product, int createdBy)
        {
            await using var conn = (SqlConnection)_db.CreateConnection();
            await conn.OpenAsync();
            await using var tx = (SqlTransaction)await conn.BeginTransactionAsync();

            try
            {
                // Insert product
                var cmd = new SqlCommand(@"
            INSERT INTO Products (SKU, Barcode, Name, Unit, RetailPrice, StandardCost, IsActive) 
            VALUES (@SKU, @Barcode, @Name, @Unit, @RetailPrice, @StandardCost, 1);
            SELECT CAST(SCOPE_IDENTITY() AS int);", conn, tx);

                cmd.Parameters.AddWithValue("@SKU", product.SKU);
                cmd.Parameters.AddWithValue("@Barcode", product.Barcode ?? "");
                cmd.Parameters.AddWithValue("@Name", product.Name);
                cmd.Parameters.AddWithValue("@Unit", product.Unit);
                cmd.Parameters.AddWithValue("@RetailPrice", product.RetailPrice);
                cmd.Parameters.AddWithValue("@StandardCost", product.StandardCost);

                var newProductId = Convert.ToInt32(await cmd.ExecuteScalarAsync());

                // Insert StockBalances for all warehouses
                var sqlStock = @"
            INSERT INTO dbo.StockBalances (ProductId, WarehouseId, QuantityOnHand, QuantityReserved, LastUpdatedAt, LastUpdatedBy)
            SELECT @ProductId, WarehouseId, 0, 0, SYSUTCDATETIME(), @CreatedBy FROM dbo.Warehouses;";

                using var cmdStock = new SqlCommand(sqlStock, conn, tx);
                cmdStock.Parameters.AddWithValue("@ProductId", newProductId);
                cmdStock.Parameters.AddWithValue("@CreatedBy", createdBy);
                await cmdStock.ExecuteNonQueryAsync();

                await tx.CommitAsync();
                return newProductId;
            }
            catch
            {
                try { await tx.RollbackAsync(); } catch { }
                throw;
            }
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
                    SaleId = reader.GetInt64(reader.GetOrdinal("SaleId")), // Changed to GetInt64
                    SaleDate = reader.GetDateTime(reader.GetOrdinal("SaleDate")),
                    TotalAmount = reader.GetDecimal(reader.GetOrdinal("TotalAmount")),
                    PaymentMethod = "Cash" // temporary placeholder
                });
            }

            return sales;
        }



        public async Task<SaleDto?> GetSaleByIdAsync(long saleId, CancellationToken ct = default)
        {
            try
            {
                await using var conn = (SqlConnection)_db.CreateConnection();
                await conn.OpenAsync(ct);

                // 1. Get Sale header
                SaleDto? sale = null;
                const string sqlSale = @"SELECT SaleId, SaleReference, RegisterId, SessionId, CustomerId, SaleDate, SubTotal, DiscountAmount, TaxAmount, TotalAmount
                                 FROM dbo.Sales
                                 WHERE SaleId = @SaleId;";

                await using (var saleCmd = new SqlCommand(sqlSale, conn))
                {
                    saleCmd.Parameters.AddWithValue("@SaleId", saleId);
                    await using var reader = await saleCmd.ExecuteReaderAsync(ct);
                    if (await reader.ReadAsync(ct))
                    {
                        sale = new SaleDto
                        {
                            SaleId = reader.GetInt64(reader.GetOrdinal("SaleId")),
                            SaleReference = reader.IsDBNull(reader.GetOrdinal("SaleReference")) ? null : reader.GetString(reader.GetOrdinal("SaleReference")),
                            RegisterId = reader.IsDBNull(reader.GetOrdinal("RegisterId")) ? (int?)null : reader.GetInt32(reader.GetOrdinal("RegisterId")),
                            SessionId = reader.IsDBNull(reader.GetOrdinal("SessionId")) ? (long?)null : reader.GetInt64(reader.GetOrdinal("SessionId")),
                            CustomerId = reader.IsDBNull(reader.GetOrdinal("CustomerId")) ? (int?)null : reader.GetInt32(reader.GetOrdinal("CustomerId")),
                            SaleDate = reader.GetDateTime(reader.GetOrdinal("SaleDate")),
                            SubTotal = reader.GetDecimal(reader.GetOrdinal("SubTotal")),
                            DiscountAmount = reader.IsDBNull(reader.GetOrdinal("DiscountAmount")) ? 0m : reader.GetDecimal(reader.GetOrdinal("DiscountAmount")),
                            TaxAmount = reader.IsDBNull(reader.GetOrdinal("TaxAmount")) ? 0m : reader.GetDecimal(reader.GetOrdinal("TaxAmount")),
                            TotalAmount = reader.GetDecimal(reader.GetOrdinal("TotalAmount")),
                            Lines = new List<SaleLineDto>(),
                            Payments = new List<PaymentDto>()
                        };
                    }
                }

                if (sale == null) return null;

                // 2. Get SaleLines
                // NOTE: order by column name must exist in your table. Adjust "SaleLineId" below if your PK column is named differently.
                const string sqlLines = @"
SELECT SaleLineId, ProductId, Quantity, UnitPrice, LineDiscountAmount, LineTaxAmount, UnitCost, WarehouseId
FROM dbo.SaleLines
WHERE SaleId = @SaleId
ORDER BY SaleLineId;";

                await using (var lineCmd = new SqlCommand(sqlLines, conn))
                {
                    lineCmd.Parameters.AddWithValue("@SaleId", saleId);
                    await using var reader = await lineCmd.ExecuteReaderAsync(ct);
                    var ordProductId = reader.GetOrdinal("ProductId");
                    var ordQty = reader.GetOrdinal("Quantity");
                    var ordUnitPrice = reader.GetOrdinal("UnitPrice");
                    var ordLineDisc = reader.GetOrdinal("LineDiscountAmount");
                    var ordLineTax = reader.GetOrdinal("LineTaxAmount");
                    var ordUnitCost = reader.GetOrdinal("UnitCost");
                    var ordWarehouseId = reader.GetOrdinal("WarehouseId");

                    while (await reader.ReadAsync(ct))
                    {
                        sale.Lines.Add(new SaleLineDto
                        {
                            ProductId = reader.IsDBNull(ordProductId) ? 0 : reader.GetInt32(ordProductId),
                            Quantity = reader.IsDBNull(ordQty) ? 0m : reader.GetDecimal(ordQty),
                            UnitPrice = reader.IsDBNull(ordUnitPrice) ? 0m : reader.GetDecimal(ordUnitPrice),
                            LineDiscountAmount = reader.IsDBNull(ordLineDisc) ? 0m : reader.GetDecimal(ordLineDisc),
                            LineTaxAmount = reader.IsDBNull(ordLineTax) ? 0m : reader.GetDecimal(ordLineTax),
                            UnitCost = reader.IsDBNull(ordUnitCost) ? (decimal?)null : reader.GetDecimal(ordUnitCost),
                            WarehouseId = reader.IsDBNull(ordWarehouseId) ? (int?)null : reader.GetInt32(ordWarehouseId)
                        });
                    }
                }

                // 3. Get Payments
                const string sqlPayments = @"
SELECT PaymentId, PaymentMethodId, Amount, CardRef, PaymentProvider
FROM dbo.Payments
WHERE SaleId = @SaleId;";

                await using (var payCmd = new SqlCommand(sqlPayments, conn))
                {
                    payCmd.Parameters.AddWithValue("@SaleId", saleId);
                    await using var reader = await payCmd.ExecuteReaderAsync(ct);
                    var ordPaymentMethodId = reader.GetOrdinal("PaymentMethodId");
                    var ordAmount = reader.GetOrdinal("Amount");
                    var ordCardRef = reader.GetOrdinal("CardRef");
                    var ordProvider = reader.GetOrdinal("PaymentProvider");

                    while (await reader.ReadAsync(ct))
                    {
                        sale.Payments.Add(new PaymentDto
                        {
                            PaymentMethodId = reader.IsDBNull(ordPaymentMethodId) ? 0 : reader.GetInt32(ordPaymentMethodId),
                            Amount = reader.IsDBNull(ordAmount) ? 0m : reader.GetDecimal(ordAmount),
                            CardRef = reader.IsDBNull(ordCardRef) ? null : reader.GetString(ordCardRef),
                            PaymentProvider = reader.IsDBNull(ordProvider) ? null : reader.GetString(ordProvider)
                        });
                    }
                }

                return sale;
            }
            catch (Exception ex)
            {
                // Helpful debugging: write to console/log the full exception so you can see the SQL error
                Console.Error.WriteLine($"GetSaleByIdAsync failed for SaleId={saleId}: {ex}");
                // rethrow so Blazor shows the error (or return null and handle in caller)
                throw new Exception($"GetSaleByIdAsync failed: {ex.Message}", ex);
            }
        }

    }
}
