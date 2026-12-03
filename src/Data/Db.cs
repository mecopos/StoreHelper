using System.Globalization;
using System.IO;
using Microsoft.Data.Sqlite;

namespace StoreHelper.Data;

/// <summary>
/// Yerel SQLite veritabanı: exe'nin bulunduğu klasörde "storehelper.db". Kurulum gerektirmez.
/// </summary>
public static class Db
{
    public static readonly string FolderPath = AppContext.BaseDirectory;
    public static readonly string FilePath = Path.Combine(FolderPath, "storehelper.db");
    private static string ConnStr => new SqliteConnectionStringBuilder { DataSource = FilePath, Cache = SqliteCacheMode.Shared }.ToString();

    public static SqliteConnection Open()
    {
        var c = new SqliteConnection(ConnStr);
        c.Open();
        return c;
    }

    public static void Init()
    {
        using var c = Open();
        Exec(c, """
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS settings (key TEXT PRIMARY KEY, value TEXT);
            CREATE TABLE IF NOT EXISTS products (
                id TEXT PRIMARY KEY, code TEXT, barcode TEXT, name TEXT, unit_code TEXT, vat_rate INTEGER,
                sale_price REAL, old_price REAL, is_weighed INTEGER, category TEXT, category_code TEXT, brand TEXT,
                is_active INTEGER, deleted INTEGER, updated_at TEXT, changed_at TEXT, plu TEXT, origin TEXT NOT NULL DEFAULT '');
            CREATE INDEX IF NOT EXISTS ix_products_changed ON products(changed_at);
            CREATE INDEX IF NOT EXISTS ix_products_barcode ON products(barcode);
            CREATE TABLE IF NOT EXISTS barcodes (code TEXT PRIMARY KEY, product_id TEXT);
            CREATE INDEX IF NOT EXISTS ix_barcodes_product ON barcodes(product_id);
            CREATE TABLE IF NOT EXISTS categories (code TEXT PRIMARY KEY, name TEXT, parent_code TEXT, level INTEGER);
            CREATE TABLE IF NOT EXISTS templates (id TEXT PRIMARY KEY, json TEXT, sort INTEGER);
            CREATE TABLE IF NOT EXISTS scales (
                id INTEGER PRIMARY KEY AUTOINCREMENT, name TEXT, ip TEXT, port INTEGER, brand INTEGER, department TEXT,
                enabled INTEGER, command TEXT, last_sent_at TEXT);
            CREATE TABLE IF NOT EXISTS history (id INTEGER PRIMARY KEY AUTOINCREMENT, at TEXT, kind TEXT, message TEXT);
            """);
        Migrate(c);
    }

    /// <summary>Eski veritabanlarına sonradan eklenen sütunlar.</summary>
    private static void Migrate(SqliteConnection c)
    {
        var cols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "PRAGMA table_info(products)";
            using var r = cmd.ExecuteReader();
            while (r.Read()) cols.Add(r.GetString(1));
        }
        if (!cols.Contains("origin"))
        {
            // Menşei: mevcut ürünlerde barkodu 869/868 ile başlayanlar TR
            Exec(c, """
                ALTER TABLE products ADD COLUMN origin TEXT NOT NULL DEFAULT '';
                UPDATE products SET origin='TR' WHERE barcode LIKE '869%' OR barcode LIKE '868%'
                    OR id IN (SELECT product_id FROM barcodes WHERE code LIKE '869%' OR code LIKE '868%');
                """);
        }
    }

    // ---------------- Yardımcılar ----------------

    public static void Exec(SqliteConnection c, string sql, params (string, object?)[] args)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (k, v) in args) cmd.Parameters.AddWithValue(k, v ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    private static string Iso(DateTime d) => d.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture);
    private static DateTime ParseIso(object v) =>
        v is string s && DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var d) ? d.ToUniversalTime() : DateTime.MinValue;

    // ---------------- Ayarlar ----------------

    public static string? Get(string key)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT value FROM settings WHERE key=$k";
        cmd.Parameters.AddWithValue("$k", key);
        return cmd.ExecuteScalar() as string;
    }

    public static void Set(string key, string? value)
    {
        using var c = Open();
        Exec(c, "INSERT INTO settings(key,value) VALUES($k,$v) ON CONFLICT(key) DO UPDATE SET value=$v", ("$k", key), ("$v", value));
    }

    public static DateTime? GetTime(string key) => Get(key) is { } s ? ParseIso(s) : null;
    public static void SetTime(string key, DateTime? value) => Set(key, value.HasValue ? Iso(value.Value) : null);

    // ---------------- Ürünler ----------------

    /// <summary>
    /// Sunucudan gelen ürünleri yazar. Ad/fiyat/barkod/birim değiştiyse changed_at güncellenir — "değişen ürünler" listesi buradan beslenir.
    /// </summary>
    public static (int added, int changed) UpsertProducts(IEnumerable<(Product p, List<string> barcodes)> items, DateTime now)
    {
        int added = 0, changed = 0;
        using var c = Open();
        using var tx = c.BeginTransaction();
        using var sel = c.CreateCommand();
        sel.CommandText = "SELECT name, sale_price, barcode, unit_code, is_active, deleted FROM products WHERE id=$id";
        var selId = sel.Parameters.Add("$id", SqliteType.Text);

        using var up = c.CreateCommand();
        up.CommandText = """
            INSERT INTO products(id,code,barcode,name,unit_code,vat_rate,sale_price,old_price,is_weighed,category,category_code,brand,is_active,deleted,updated_at,changed_at,plu,origin)
            VALUES($id,$code,$barcode,$name,$unit,$vat,$price,NULL,$w,$cat,$catc,$brand,$act,$del,$upd,$chg,'',$origin)
            ON CONFLICT(id) DO UPDATE SET code=$code, barcode=$barcode, name=$name, unit_code=$unit, vat_rate=$vat,
                old_price = CASE WHEN sale_price <> $price THEN sale_price ELSE old_price END,
                sale_price=$price, is_weighed=$w, category=$cat, category_code=$catc, brand=$brand, is_active=$act, deleted=$del,
                updated_at=$upd, changed_at = COALESCE($chg, changed_at), origin=$origin
            """;
        string[] names = ["$id", "$code", "$barcode", "$name", "$unit", "$vat", "$price", "$w", "$cat", "$catc", "$brand", "$act", "$del", "$upd", "$chg", "$origin"];
        // Tip belirtilmez: SQLite değerin kendi tipini (REAL/INTEGER/TEXT) saklar
        foreach (var n in names) up.Parameters.Add(new SqliteParameter { ParameterName = n });

        using var delBc = c.CreateCommand();
        delBc.CommandText = "DELETE FROM barcodes WHERE product_id=$id";
        var delBcId = delBc.Parameters.Add("$id", SqliteType.Text);
        using var insBc = c.CreateCommand();
        insBc.CommandText = "INSERT OR REPLACE INTO barcodes(code, product_id) VALUES($c,$id)";
        var insC = insBc.Parameters.Add("$c", SqliteType.Text);
        var insId = insBc.Parameters.Add("$id", SqliteType.Text);

        foreach (var (p, bcs) in items)
        {
            sel.Transaction = up.Transaction = delBc.Transaction = insBc.Transaction = tx;
            selId.Value = p.Id;
            DateTime? chg = null;
            using (var r = sel.ExecuteReader())
            {
                if (!r.Read()) { added++; chg = now; }
                else
                {
                    bool diff = r.GetString(0) != p.Name || (decimal)r.GetDouble(1) != p.SalePrice
                                || (r.IsDBNull(2) ? "" : r.GetString(2)) != p.Barcode || r.GetString(3) != p.UnitCode
                                || (r.GetInt64(4) == 1) != p.IsActive || (r.GetInt64(5) == 1) != p.Deleted;
                    if (diff) { changed++; chg = now; }
                }
            }
            object?[] vals = [p.Id, p.Code, p.Barcode, p.Name, p.UnitCode, p.VatRate, (double)p.SalePrice, p.IsWeighed ? 1 : 0,
                p.Category, p.CategoryCode, p.Brand, p.IsActive ? 1 : 0, p.Deleted ? 1 : 0, Iso(p.UpdatedAt), chg.HasValue ? Iso(chg.Value) : null, p.Origin];
            for (int i = 0; i < names.Length; i++) up.Parameters[names[i]].Value = vals[i] ?? DBNull.Value;
            up.ExecuteNonQuery();

            delBcId.Value = p.Id;
            delBc.ExecuteNonQuery();
            insId.Value = p.Id;
            foreach (var b in bcs.Distinct()) { insC.Value = b; insBc.ExecuteNonQuery(); }
        }
        tx.Commit();
        return (added, changed);
    }

    /// <summary>Tam senkronda sunucunun göndermediği ürünler silinmiş sayılır.</summary>
    public static int MarkMissingDeleted(HashSet<string> keepIds)
    {
        using var c = Open();
        using var tx = c.BeginTransaction();
        var ids = new List<string>();
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "SELECT id FROM products WHERE deleted=0";
            using var r = cmd.ExecuteReader();
            while (r.Read()) if (!keepIds.Contains(r.GetString(0))) ids.Add(r.GetString(0));
        }
        foreach (var id in ids) Exec(c, "UPDATE products SET deleted=1, is_active=0 WHERE id=$id", ("$id", id));
        tx.Commit();
        return ids.Count;
    }

    public static List<Product> LoadProducts()
    {
        var list = new List<Product>();
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            SELECT id,code,barcode,name,unit_code,vat_rate,sale_price,old_price,is_weighed,category,category_code,brand,is_active,deleted,updated_at,changed_at,plu,origin
            FROM products WHERE deleted=0 ORDER BY name COLLATE NOCASE
            """;
        using var r = cmd.ExecuteReader();
        string S(int i) => r.IsDBNull(i) ? "" : r.GetString(i);
        while (r.Read())
        {
            list.Add(new Product
            {
                Id = S(0), Code = S(1), Barcode = S(2), Name = S(3), UnitCode = S(4), VatRate = r.IsDBNull(5) ? 0 : r.GetInt32(5),
                SalePrice = (decimal)Math.Round(r.GetDouble(6), 2), OldPrice = r.IsDBNull(7) ? null : (decimal)Math.Round(r.GetDouble(7), 2),
                IsWeighed = r.GetInt64(8) == 1, Category = S(9), CategoryCode = S(10), Brand = S(11),
                IsActive = r.GetInt64(12) == 1, Deleted = r.GetInt64(13) == 1, UpdatedAt = ParseIso(S(14)), ChangedAt = ParseIso(S(15)), Plu = S(16), Origin = S(17),
            });
        }
        return list;
    }

    public static Dictionary<string, string> BarcodeIndex()
    {
        var map = new Dictionary<string, string>();
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT code, product_id FROM barcodes";
        using var r = cmd.ExecuteReader();
        while (r.Read()) map[r.GetString(0)] = r.GetString(1);
        return map;
    }

    public static void SetPlu(string productId, string plu)
    {
        using var c = Open();
        Exec(c, "UPDATE products SET plu=$p WHERE id=$id", ("$p", plu.Trim()), ("$id", productId));
    }

    public static void SetOrigin(string productId, string origin)
    {
        using var c = Open();
        Exec(c, "UPDATE products SET origin=$o WHERE id=$id", ("$o", origin), ("$id", productId));
    }

    public static int ProductCount()
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM products WHERE deleted=0";
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    public static void ClearProducts()
    {
        using var c = Open();
        Exec(c, "DELETE FROM products; DELETE FROM barcodes; DELETE FROM categories;");
    }

    // ---------------- Kategoriler ----------------

    public static void ReplaceCategories(IEnumerable<Category> cats)
    {
        using var c = Open();
        using var tx = c.BeginTransaction();
        Exec(c, "DELETE FROM categories");
        foreach (var k in cats)
            Exec(c, "INSERT OR REPLACE INTO categories(code,name,parent_code,level) VALUES($c,$n,$p,$l)",
                ("$c", k.Code), ("$n", k.Name), ("$p", k.ParentCode), ("$l", k.Level));
        tx.Commit();
    }

    public static List<Category> LoadCategories()
    {
        var list = new List<Category>();
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT code,name,parent_code,level FROM categories ORDER BY code";
        using var r = cmd.ExecuteReader();
        while (r.Read())
            list.Add(new Category { Code = r.GetString(0), Name = r.IsDBNull(1) ? "" : r.GetString(1), ParentCode = r.IsDBNull(2) ? "" : r.GetString(2), Level = r.IsDBNull(3) ? 1 : r.GetInt32(3) });
        return list;
    }

    // ---------------- Etiket şablonları ----------------

    public static List<(string id, string json)> LoadTemplates()
    {
        var list = new List<(string, string)>();
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT id, json FROM templates ORDER BY sort, rowid";
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add((r.GetString(0), r.GetString(1)));
        return list;
    }

    public static void SaveTemplate(string id, string json, int sort)
    {
        using var c = Open();
        Exec(c, "INSERT INTO templates(id,json,sort) VALUES($i,$j,$s) ON CONFLICT(id) DO UPDATE SET json=$j", ("$i", id), ("$j", json), ("$s", sort));
    }

    public static void DeleteTemplate(string id)
    {
        using var c = Open();
        Exec(c, "DELETE FROM templates WHERE id=$i", ("$i", id));
    }

    // ---------------- Teraziler ----------------

    public static List<ScaleDef> LoadScales()
    {
        var list = new List<ScaleDef>();
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT id,name,ip,port,brand,department,enabled,command,last_sent_at FROM scales ORDER BY id";
        using var r = cmd.ExecuteReader();
        while (r.Read())
            list.Add(new ScaleDef
            {
                Id = r.GetInt64(0), Name = r.GetString(1), Ip = r.GetString(2), Port = r.GetInt32(3), Brand = (ScaleBrand)r.GetInt32(4),
                Department = r.IsDBNull(5) ? "1" : r.GetString(5), Enabled = r.GetInt64(6) == 1, Command = r.IsDBNull(7) ? "" : r.GetString(7),
                LastSentAt = r.IsDBNull(8) ? null : ParseIso(r.GetString(8)),
            });
        return list;
    }

    public static void SaveScale(ScaleDef s)
    {
        using var c = Open();
        var args = new (string, object?)[] { ("$n", s.Name), ("$ip", s.Ip), ("$p", s.Port), ("$b", (int)s.Brand), ("$d", s.Department),
            ("$e", s.Enabled ? 1 : 0), ("$c", s.Command), ("$l", s.LastSentAt.HasValue ? Iso(s.LastSentAt.Value) : null), ("$id", s.Id) };
        if (s.Id == 0)
        {
            Exec(c, "INSERT INTO scales(name,ip,port,brand,department,enabled,command,last_sent_at) VALUES($n,$ip,$p,$b,$d,$e,$c,$l)", args);
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT last_insert_rowid()";
            s.Id = (long)cmd.ExecuteScalar()!;
        }
        else Exec(c, "UPDATE scales SET name=$n, ip=$ip, port=$p, brand=$b, department=$d, enabled=$e, command=$c, last_sent_at=$l WHERE id=$id", args);
    }

    public static void DeleteScale(long id)
    {
        using var c = Open();
        Exec(c, "DELETE FROM scales WHERE id=$id", ("$id", id));
    }

    // ---------------- Geçmiş ----------------

    public static void AddHistory(string kind, string message)
    {
        using var c = Open();
        Exec(c, "INSERT INTO history(at,kind,message) VALUES($a,$k,$m)", ("$a", Iso(DateTime.UtcNow)), ("$k", kind), ("$m", message));
        Exec(c, "DELETE FROM history WHERE id NOT IN (SELECT id FROM history ORDER BY id DESC LIMIT 500)");
    }

    public static List<(DateTime at, string kind, string message)> LoadHistory(int limit = 100)
    {
        var list = new List<(DateTime, string, string)>();
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT at,kind,message FROM history ORDER BY id DESC LIMIT $l";
        cmd.Parameters.AddWithValue("$l", limit);
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add((ParseIso(r.GetString(0)), r.GetString(1), r.GetString(2)));
        return list;
    }
}
