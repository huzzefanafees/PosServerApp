using Microsoft.Data.SqlClient;
using PosServerApp.Data;
using PosServerApp.Models;

namespace PosServerApp.Services
{
    public interface ICatalogService
    {
        Task<List<ProductView>> GetActiveProductsAsync(CancellationToken ct = default);
        Task<List<Warehouse>> GetWarehousesAsync(CancellationToken ct = default); // Added
    }

    public class CatalogService : ICatalogService
    {
        private readonly IDbConnectionFactory _db;
        public CatalogService(IDbConnectionFactory db) => _db = db;

        public async Task<List<ProductView>> GetActiveProductsAsync(CancellationToken ct = default)
        {
            var list = new List<ProductView>();
            await using var conn = _db.CreateConnection();
            await conn.OpenAsync(ct);

            const string sql = "SELECT p.ProductId, p.Name, p.RetailPrice, s.QuantityOnHand FROM dbo.Products p\r\ninner join dbo.StockBalances s on p.ProductId = s.ProductId\r\nWHERE IsActive = 1;";
            await using var cmd = new SqlCommand(sql, conn);
            await using var rdr = await cmd.ExecuteReaderAsync(ct);
            while (await rdr.ReadAsync(ct))
            {
                list.Add(new ProductView
                {
                    ProductId = rdr.GetInt32(0),
                    Name = rdr.GetString(1),
                    RetailPrice = rdr.GetDecimal(2),
                    QuantityOnHand = Convert.ToInt32(rdr.GetDecimal(3))
                });
            }
            return list;
        }

        public async Task<List<Warehouse>> GetWarehousesAsync(CancellationToken ct = default)
        {
            var list = new List<Warehouse>();
            await using var conn = _db.CreateConnection();
            await conn.OpenAsync(ct);
            const string sql = "SELECT WarehouseId, Name, Code, IsMain FROM dbo.Warehouses;";
            await using var cmd = new SqlCommand(sql, conn);
            await using var rdr = await cmd.ExecuteReaderAsync(ct);
            while (await rdr.ReadAsync(ct))
            {
                list.Add(new Warehouse
                {
                    WarehouseId = rdr.GetInt32(0),
                    Name = rdr.GetString(1),
                    Code = rdr.GetString(2),
                    IsMain = rdr.GetBoolean(3)
                });
            }
            return list;
        }
    }
}
