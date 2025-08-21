using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.Data.SqlClient;
using PosServerApp.Models;

namespace PosServerApp.Repositories
{
    public class ReportsRepository
    {
        private readonly string _connectionString;

        public ReportsRepository(IConfiguration configuration)
        {
            _connectionString = configuration.GetConnectionString("PosDb");
        }

        public async Task<List<DailySalesReport>> GetDailySalesAsync(DateTime fromDate, DateTime toDate)
        {
            if (toDate < fromDate)
            {
                // swap to be safe
                var t = toDate;
                toDate = fromDate;
                fromDate = t;
            }

            var result = new List<DailySalesReport>();

            await using var conn = new SqlConnection(_connectionString);
            await conn.OpenAsync();

            var sql = @"
SELECT
    CAST(s.SaleDate AS DATE) AS SaleDate,
    SUM(si.Quantity) AS TotalQuantity,
    SUM(si.Quantity * si.UnitPrice) AS TotalAmount
FROM dbo.Sales s
INNER JOIN dbo.SaleLines si ON s.SaleId = si.SaleId
WHERE s.SaleDate >= @fromDate AND s.SaleDate < DATEADD(day, 1, @toDate)
GROUP BY CAST(s.SaleDate AS DATE)
ORDER BY SaleDate;";

            await using var cmd = new SqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("@fromDate", fromDate.Date);
            cmd.Parameters.AddWithValue("@toDate", toDate.Date);

            await using var reader = await cmd.ExecuteReaderAsync();

            var ordSaleDate = reader.GetOrdinal("SaleDate");
            var ordTotalQty = reader.GetOrdinal("TotalQuantity");
            var ordTotalAmt = reader.GetOrdinal("TotalAmount");

            while (await reader.ReadAsync())
            {
                var saleDate = reader.IsDBNull(ordSaleDate) ? DateTime.MinValue : reader.GetDateTime(ordSaleDate);

                // TotalQuantity and TotalAmount are decimal in DB; read as decimal
                decimal totalQty = reader.IsDBNull(ordTotalQty) ? 0m : reader.GetDecimal(ordTotalQty);
                decimal totalAmt = reader.IsDBNull(ordTotalAmt) ? 0m : reader.GetDecimal(ordTotalAmt);

                result.Add(new DailySalesReport
                {
                    SaleDate = saleDate,
                    TotalQuantity = totalQty,
                    TotalAmount = totalAmt
                });
            }

            return result;
        }
    }
}
