using Microsoft.Data.SqlClient;

namespace PosServerApp.Data
{
    public interface IDbConnectionFactory
    {
        SqlConnection CreateConnection();
    }

    public class DbConnectionFactory : IDbConnectionFactory
    {
        private readonly IConfiguration _config;
        private readonly string _conn;
        public DbConnectionFactory(IConfiguration config)
        {
            _config = config;
            _conn = _config.GetConnectionString("PosDb");
        }

        public SqlConnection CreateConnection() => new SqlConnection(_conn);
    }
}
