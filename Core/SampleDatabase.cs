using Microsoft.Data.Sqlite;

namespace DbViewer.Core;

/// <summary>Creates a small demo SQLite database so the tool is useful right after the first start.</summary>
public static class SampleDatabase
{
    public static string DefaultPath => Path.Combine(ConnectionStore.AppDataDir, "sample.db");

    public static async Task<string> CreateAsync(string path, CancellationToken ct = default)
    {
        var folder = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(folder))
        {
            Directory.CreateDirectory(folder);
        }

        if (File.Exists(path))
        {
            File.Delete(path);
        }

        var connectionString = new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadWriteCreate }.ToString();
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(ct);

        const string schema = """
            PRAGMA foreign_keys = ON;

            CREATE TABLE customers (
                id         INTEGER PRIMARY KEY AUTOINCREMENT,
                name       TEXT    NOT NULL,
                email      TEXT,
                city       TEXT,
                created_at TEXT    NOT NULL
            );

            CREATE TABLE products (
                id    INTEGER PRIMARY KEY AUTOINCREMENT,
                sku   TEXT    NOT NULL UNIQUE,
                name  TEXT    NOT NULL,
                price REAL    NOT NULL,
                stock INTEGER NOT NULL DEFAULT 0
            );

            CREATE TABLE orders (
                id          INTEGER PRIMARY KEY AUTOINCREMENT,
                customer_id INTEGER NOT NULL REFERENCES customers(id),
                status      TEXT    NOT NULL,
                total       REAL    NOT NULL,
                ordered_at  TEXT    NOT NULL
            );

            CREATE INDEX ix_orders_customer ON orders(customer_id);
            CREATE INDEX ix_orders_status ON orders(status);

            CREATE TABLE order_items (
                order_id   INTEGER NOT NULL REFERENCES orders(id),
                product_id INTEGER NOT NULL REFERENCES products(id),
                quantity   INTEGER NOT NULL,
                unit_price REAL    NOT NULL,
                PRIMARY KEY (order_id, product_id)
            );

            CREATE VIEW v_order_summary AS
            SELECT o.id AS order_id,
                   c.name AS customer,
                   o.status,
                   o.total,
                   o.ordered_at,
                   (SELECT COUNT(*) FROM order_items oi WHERE oi.order_id = o.id) AS item_count
            FROM orders o
            JOIN customers c ON c.id = o.customer_id;
            """;

        await using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = schema;
            await cmd.ExecuteNonQueryAsync(ct);
        }

        var random = new Random(2024);
        string[] cities = { "上海", "北京", "深圳", "杭州", "成都", "广州", "南京", "武汉" };
        string[] firstNames = { "张", "李", "王", "赵", "陈", "刘", "杨", "黄", "周", "吴" };
        string[] givenNames = { "伟", "芳", "娜", "敏", "静", "强", "磊", "洋", "艳", "勇" };
        string[] statuses = { "new", "paid", "shipped", "done", "cancelled" };
        string[] products = { "机械键盘", "无线鼠标", "27 寸显示器", "USB-C 扩展坞", "降噪耳机", "人体工学椅", "笔记本支架", "移动硬盘", "网络摄像头", "桌面音箱" };

        await using var transaction = await connection.BeginTransactionAsync(ct);

        await using (var cmd = connection.CreateCommand())
        {
            cmd.Transaction = (SqliteTransaction)transaction;
            cmd.CommandText = "INSERT INTO customers(name, email, city, created_at) VALUES (@n, @e, @c, @d)";
            var pn = cmd.Parameters.Add("@n", SqliteType.Text);
            var pe = cmd.Parameters.Add("@e", SqliteType.Text);
            var pc = cmd.Parameters.Add("@c", SqliteType.Text);
            var pd = cmd.Parameters.Add("@d", SqliteType.Text);
            for (var i = 1; i <= 40; i++)
            {
                pn.Value = firstNames[random.Next(firstNames.Length)] + givenNames[random.Next(givenNames.Length)] + i;
                pe.Value = $"user{i:D2}@example.com";
                pc.Value = cities[random.Next(cities.Length)];
                pd.Value = DateTime.Today.AddDays(-random.Next(30, 900)).ToString("yyyy-MM-dd HH:mm:ss");
                await cmd.ExecuteNonQueryAsync(ct);
            }
        }

        await using (var cmd = connection.CreateCommand())
        {
            cmd.Transaction = (SqliteTransaction)transaction;
            cmd.CommandText = "INSERT INTO products(sku, name, price, stock) VALUES (@s, @n, @p, @q)";
            var ps = cmd.Parameters.Add("@s", SqliteType.Text);
            var pn = cmd.Parameters.Add("@n", SqliteType.Text);
            var pp = cmd.Parameters.Add("@p", SqliteType.Real);
            var pq = cmd.Parameters.Add("@q", SqliteType.Integer);
            for (var i = 0; i < products.Length; i++)
            {
                ps.Value = $"SKU-{i + 1:D3}";
                pn.Value = products[i];
                pp.Value = Math.Round(29 + random.NextDouble() * 900, 2);
                pq.Value = random.Next(0, 500);
                await cmd.ExecuteNonQueryAsync(ct);
            }
        }

        await InsertOrdersAsync(connection, (SqliteTransaction)transaction, random, statuses, ct);
        await transaction.CommitAsync(ct);
        return path;
    }

    private static async Task InsertOrdersAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Random random,
        string[] statuses,
        CancellationToken ct)
    {
        var orderIds = new List<long>();
        await using (var cmd = connection.CreateCommand())
        {
            cmd.Transaction = transaction;
            cmd.CommandText = "INSERT INTO orders(customer_id, status, total, ordered_at) VALUES (@c, @s, @t, @d); SELECT last_insert_rowid();";
            var pc = cmd.Parameters.Add("@c", SqliteType.Integer);
            var ps = cmd.Parameters.Add("@s", SqliteType.Text);
            var pt = cmd.Parameters.Add("@t", SqliteType.Real);
            var pd = cmd.Parameters.Add("@d", SqliteType.Text);
            for (var i = 0; i < 160; i++)
            {
                pc.Value = random.Next(1, 41);
                ps.Value = statuses[random.Next(statuses.Length)];
                pt.Value = Math.Round(50 + random.NextDouble() * 4000, 2);
                pd.Value = DateTime.Today.AddDays(-random.Next(0, 400))
                    .AddMinutes(random.Next(0, 1440))
                    .ToString("yyyy-MM-dd HH:mm:ss");
                orderIds.Add(Convert.ToInt64(await cmd.ExecuteScalarAsync(ct), System.Globalization.CultureInfo.InvariantCulture));
            }
        }

        await using (var cmd = connection.CreateCommand())
        {
            cmd.Transaction = transaction;
            cmd.CommandText = "INSERT INTO order_items(order_id, product_id, quantity, unit_price) VALUES (@o, @p, @q, @u)";
            var po = cmd.Parameters.Add("@o", SqliteType.Integer);
            var pp = cmd.Parameters.Add("@p", SqliteType.Integer);
            var pq = cmd.Parameters.Add("@q", SqliteType.Integer);
            var pu = cmd.Parameters.Add("@u", SqliteType.Real);
            foreach (var orderId in orderIds)
            {
                var itemCount = random.Next(1, 5);
                var used = new HashSet<int>();
                for (var i = 0; i < itemCount; i++)
                {
                    var productId = random.Next(1, 11);
                    if (!used.Add(productId))
                    {
                        continue;
                    }

                    po.Value = orderId;
                    pp.Value = productId;
                    pq.Value = random.Next(1, 4);
                    pu.Value = Math.Round(29 + random.NextDouble() * 500, 2);
                    await cmd.ExecuteNonQueryAsync(ct);
                }
            }
        }
    }
}
