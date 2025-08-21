using PosServerApp.Models;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace PosServerApp.Repositories
{
    public interface ISalesRepository
    {
        Task<long> CreateSaleAsync(SaleDto sale, int createdByUserId, CancellationToken ct = default);
        Task<List<Product>> GetProductsAsync();
        Task<int> AddProductAsync(Product product, int createdBy);
        Task UpdateProductAsync(Product product);
        Task DeleteProductAsync(int productId);
        Task<List<StockViewModel>> GetStockAsync();
        Task<List<SaleHistory>> GetSalesHistoryAsync(DateTime? fromDate = null, DateTime? toDate = null);
        Task<SaleDto?> GetSaleByIdAsync(long saleId, CancellationToken ct = default);
    }
}
