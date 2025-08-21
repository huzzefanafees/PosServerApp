using PosServerApp.Models;
using PosServerApp.Repositories;

namespace PosServerApp.Services
{
    public interface ISalesService
    {
        Task<long> CreateSaleAsync(SaleDto dto, int createdByUserId = 1);
    }

    public class SalesService : ISalesService
    {
        private readonly ISalesRepository _repo;
        public SalesService(ISalesRepository repo) => _repo = repo;

        public Task<long> CreateSaleAsync(SaleDto dto, int createdByUserId = 1)
            => _repo.CreateSaleAsync(dto, createdByUserId);
    }
}
