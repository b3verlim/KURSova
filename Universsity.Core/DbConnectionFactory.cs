using Npgsql;
using System;
using System.Collections.Generic;
using System.Text;

namespace Universsity.Core
{
    public class DbConnectionFactory
    {
        private readonly string _host = "localhost";
        private readonly string _port = "5432";
        private readonly string _user = "postgres";
        private readonly string _password = "199169"; 

        public NpgsqlConnection CreateConnection(string dbName)
        {
            string connString = $"Host={_host};Port={_port};Username={_user};Password={_password};Database={dbName}";
            var conn = new NpgsqlConnection(connString);
            conn.Open();
            return conn;
        }
    }
}
