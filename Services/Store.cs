using System.Globalization;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;

namespace InclusiveCity;

public class Store
{
    const int MaxPhotoBytes = 5 * 1024 * 1024;
    const double MinLatitude = 44.7626575;
    const double MaxLatitude = 44.8981601;
    const double MinLongitude = 65.3851204;
    const double MaxLongitude = 65.5794960;

    readonly string _connectionString;
    readonly IPasswordHasher<AppUser> _passwordHasher;
    readonly SemaphoreSlim _writeGate = new(1, 1);
    HashSet<(int UserId, int PlaceId)> _favorites = new();

    public List<Place> Places { get; private set; } = new();
    public List<Review> Reviews { get; private set; } = new();
    public List<Report> Reports { get; private set; } = new();
    public List<AppUser> Users { get; private set; } = new();

    public Store(IWebHostEnvironment environment, IPasswordHasher<AppUser> passwordHasher)
    {
        var dataDirectory = Path.Combine(environment.ContentRootPath, "App_Data");
        Directory.CreateDirectory(dataDirectory);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(dataDirectory, "inclusivecity.db"),
            ForeignKeys = true
        }.ToString();
        _passwordHasher = passwordHasher;
    }

    public bool HasAdministrator => Users.Any(user => user.Role == "admin");
    public Place? Place(int id) => Places.FirstOrDefault(place => place.Id == id);
    public int AvgIndex
    {
        get
        {
            var verified = Places.Where(place => place.FeaturesVerified).ToList();
            return verified.Count == 0 ? 0 : (int)Math.Round(verified.Average(place => place.Index));
        }
    }

    public async Task InitializeAsync()
    {
        await _writeGate.WaitAsync();
        try
        {
            await using var connection = await OpenConnectionAsync();
            await using (var command = connection.CreateCommand())
            {
                command.CommandText = """
                    PRAGMA foreign_keys = ON;
                    CREATE TABLE IF NOT EXISTS Places (
                        Id INTEGER PRIMARY KEY AUTOINCREMENT,
                        Name TEXT NOT NULL,
                        Category TEXT NOT NULL,
                        Address TEXT NOT NULL,
                        Latitude REAL NOT NULL,
                        Longitude REAL NOT NULL,
                        Features INTEGER NOT NULL DEFAULT 0,
                        FeaturesVerified INTEGER NOT NULL DEFAULT 0
                    );
                    CREATE TABLE IF NOT EXISTS Users (
                        Id INTEGER PRIMARY KEY AUTOINCREMENT,
                        Name TEXT NOT NULL,
                        Email TEXT NOT NULL COLLATE NOCASE UNIQUE,
                        PasswordHash TEXT NOT NULL,
                        Role TEXT NOT NULL CHECK (Role IN ('user', 'admin')),
                        CreatedAt TEXT NOT NULL
                    );
                    CREATE UNIQUE INDEX IF NOT EXISTS IX_Users_SingleAdmin
                        ON Users(Role) WHERE Role = 'admin';
                    CREATE TABLE IF NOT EXISTS Reviews (
                        Id INTEGER PRIMARY KEY AUTOINCREMENT,
                        PlaceId INTEGER NOT NULL REFERENCES Places(Id) ON DELETE CASCADE,
                        UserId INTEGER NOT NULL REFERENCES Users(Id) ON DELETE CASCADE,
                        Stars INTEGER NOT NULL CHECK (Stars BETWEEN 1 AND 5),
                        Text TEXT NOT NULL,
                        Approved INTEGER NOT NULL DEFAULT 0,
                        CreatedAt TEXT NOT NULL
                    );
                    CREATE TABLE IF NOT EXISTS Reports (
                        Id INTEGER PRIMARY KEY AUTOINCREMENT,
                        PlaceId INTEGER NOT NULL REFERENCES Places(Id) ON DELETE CASCADE,
                        PlaceName TEXT NOT NULL,
                        UserId INTEGER NOT NULL REFERENCES Users(Id) ON DELETE CASCADE,
                        Description TEXT NOT NULL,
                        Status TEXT NOT NULL CHECK (Status IN ('new', 'work', 'done')),
                        PhotoName TEXT NOT NULL DEFAULT '',
                        PhotoContentType TEXT NOT NULL DEFAULT '',
                        PhotoData BLOB,
                        CreatedAt TEXT NOT NULL
                    );
                    CREATE TABLE IF NOT EXISTS Favorites (
                        UserId INTEGER NOT NULL REFERENCES Users(Id) ON DELETE CASCADE,
                        PlaceId INTEGER NOT NULL REFERENCES Places(Id) ON DELETE CASCADE,
                        PRIMARY KEY (UserId, PlaceId)
                    );
                    """;
                await command.ExecuteNonQueryAsync();
            }

            var placeCount = await ScalarIntAsync(connection, "SELECT COUNT(*) FROM Places;");
            if (placeCount == 0)
            {
                foreach (var place in InitialPlaces())
                    await InsertPlaceAsync(connection, place);
            }

            await LoadCacheAsync(connection);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    public async Task<AppUser?> RegisterUserAsync(string name, string email, string password)
    {
        var user = new AppUser
        {
            Name = name.Trim(),
            Email = email.Trim().ToLowerInvariant(),
            Role = "user"
        };
        user.PasswordHash = _passwordHasher.HashPassword(user, password);

        try
        {
            return await ExecuteWriteAsync(async connection =>
            {
                await using var command = connection.CreateCommand();
                command.CommandText = """
                    INSERT INTO Users (Name, Email, PasswordHash, Role, CreatedAt)
                    VALUES ($name, $email, $hash, 'user', $createdAt);
                    """;
                command.Parameters.AddWithValue("$name", user.Name);
                command.Parameters.AddWithValue("$email", user.Email);
                command.Parameters.AddWithValue("$hash", user.PasswordHash);
                command.Parameters.AddWithValue("$createdAt", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
                await command.ExecuteNonQueryAsync();
                await using var idQuery = connection.CreateCommand();
                idQuery.CommandText = "SELECT last_insert_rowid();";
                user.Id = Convert.ToInt32(await idQuery.ExecuteScalarAsync(), CultureInfo.InvariantCulture);
                return PublicUser(user);
            });
        }
        catch (SqliteException exception) when (exception.SqliteErrorCode == 19)
        {
            return null;
        }
    }

    public async Task<AppUser?> CreateInitialAdminAsync(string name, string email, string password)
    {
        var user = new AppUser
        {
            Name = name.Trim(),
            Email = email.Trim().ToLowerInvariant(),
            Role = "admin"
        };
        user.PasswordHash = _passwordHasher.HashPassword(user, password);

        try
        {
            return await ExecuteWriteAsync(async connection =>
            {
                using var transaction = connection.BeginTransaction();
                await using (var check = connection.CreateCommand())
                {
                    check.Transaction = transaction;
                    check.CommandText = "SELECT COUNT(*) FROM Users WHERE Role = 'admin';";
                    if (Convert.ToInt32(await check.ExecuteScalarAsync(), CultureInfo.InvariantCulture) > 0)
                    {
                        transaction.Rollback();
                        return null;
                    }
                }

                await using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = """
                    INSERT INTO Users (Name, Email, PasswordHash, Role, CreatedAt)
                    VALUES ($name, $email, $hash, 'admin', $createdAt);
                    """;
                command.Parameters.AddWithValue("$name", user.Name);
                command.Parameters.AddWithValue("$email", user.Email);
                command.Parameters.AddWithValue("$hash", user.PasswordHash);
                command.Parameters.AddWithValue("$createdAt", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
                await command.ExecuteNonQueryAsync();
                await using var idQuery = connection.CreateCommand();
                idQuery.Transaction = transaction;
                idQuery.CommandText = "SELECT last_insert_rowid();";
                user.Id = Convert.ToInt32(await idQuery.ExecuteScalarAsync(), CultureInfo.InvariantCulture);
                transaction.Commit();
                return PublicUser(user);
            });
        }
        catch (SqliteException exception) when (exception.SqliteErrorCode == 19)
        {
            return null;
        }
    }

    public AppUser? ValidateCredentials(string email, string password)
    {
        var user = Users.FirstOrDefault(candidate => candidate.Email.Equals(email.Trim(), StringComparison.OrdinalIgnoreCase));
        if (user == null)
            return null;

        var result = _passwordHasher.VerifyHashedPassword(user, user.PasswordHash, password);
        return result == PasswordVerificationResult.Failed ? null : PublicUser(user);
    }

    public async Task<bool> ChangePasswordAsync(int userId, string currentPassword, string newPassword)
    {
        var user = Users.FirstOrDefault(candidate => candidate.Id == userId);
        if (user == null || _passwordHasher.VerifyHashedPassword(user, user.PasswordHash, currentPassword) == PasswordVerificationResult.Failed)
            return false;

        var passwordHash = _passwordHasher.HashPassword(user, newPassword);
        return await ExecuteWriteAsync(async connection =>
        {
            await using var command = connection.CreateCommand();
            command.CommandText = "UPDATE Users SET PasswordHash = $hash WHERE Id = $id;";
            command.Parameters.AddWithValue("$hash", passwordHash);
            command.Parameters.AddWithValue("$id", userId);
            return await command.ExecuteNonQueryAsync() == 1;
        });
    }

    public async Task AddPlaceAsync(Place place, bool isAdmin)
    {
        EnsureAdmin(isAdmin);
        ValidatePlace(place);
        await ExecuteWriteAsync(async connection =>
        {
            await InsertPlaceAsync(connection, place);
            return true;
        });
    }

    public async Task UpdatePlaceAsync(Place place, bool isAdmin)
    {
        EnsureAdmin(isAdmin);
        ValidatePlace(place);
        await ExecuteWriteAsync(async connection =>
        {
            await using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE Places
                SET Name = $name, Category = $category, Address = $address,
                    Latitude = $latitude, Longitude = $longitude,
                    Features = $features, FeaturesVerified = $verified
                WHERE Id = $id;
                """;
            AddPlaceParameters(command, place);
            command.Parameters.AddWithValue("$id", place.Id);
            return await command.ExecuteNonQueryAsync() == 1;
        });
    }

    public async Task DeletePlaceAsync(int id, bool isAdmin)
    {
        EnsureAdmin(isAdmin);
        await ExecuteWriteAsync(async connection =>
        {
            await using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM Places WHERE Id = $id;";
            command.Parameters.AddWithValue("$id", id);
            return await command.ExecuteNonQueryAsync() == 1;
        });
    }

    public async Task AddReviewAsync(int placeId, int userId, int stars, string text)
    {
        if (stars is < 1 or > 5 || string.IsNullOrWhiteSpace(text))
            throw new ArgumentException("A review must include a rating from 1 to 5 and text.");

        await ExecuteWriteAsync(async connection =>
        {
            await using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO Reviews (PlaceId, UserId, Stars, Text, Approved, CreatedAt)
                VALUES ($placeId, $userId, $stars, $text, 0, $createdAt);
                """;
            command.Parameters.AddWithValue("$placeId", placeId);
            command.Parameters.AddWithValue("$userId", userId);
            command.Parameters.AddWithValue("$stars", stars);
            command.Parameters.AddWithValue("$text", text.Trim());
            command.Parameters.AddWithValue("$createdAt", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            await command.ExecuteNonQueryAsync();
            return true;
        });
    }

    public async Task SetReviewApprovalAsync(int reviewId, bool approved, bool isAdmin)
    {
        EnsureAdmin(isAdmin);
        await ExecuteWriteAsync(async connection =>
        {
            await using var command = connection.CreateCommand();
            command.CommandText = "UPDATE Reviews SET Approved = $approved WHERE Id = $id;";
            command.Parameters.AddWithValue("$approved", approved ? 1 : 0);
            command.Parameters.AddWithValue("$id", reviewId);
            return await command.ExecuteNonQueryAsync() == 1;
        });
    }

    public async Task DeleteReviewAsync(int reviewId, bool isAdmin)
    {
        EnsureAdmin(isAdmin);
        await ExecuteWriteAsync(async connection =>
        {
            await using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM Reviews WHERE Id = $id;";
            command.Parameters.AddWithValue("$id", reviewId);
            return await command.ExecuteNonQueryAsync() == 1;
        });
    }

    public async Task AddReportAsync(int placeId, int userId, string description, string photoName, string photoContentType, byte[]? photoData)
    {
        if (string.IsNullOrWhiteSpace(description))
            throw new ArgumentException("A report must include a description.");
        if (photoData is { Length: > MaxPhotoBytes } || (photoData != null && !IsSupportedImage(photoContentType, photoData)))
            throw new ArgumentException("The attachment must be a JPEG, PNG, or WebP image no larger than 5 MB.");

        var place = Place(placeId) ?? throw new ArgumentException("The selected place does not exist.");
        await ExecuteWriteAsync(async connection =>
        {
            await using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO Reports (PlaceId, PlaceName, UserId, Description, Status, PhotoName, PhotoContentType, PhotoData, CreatedAt)
                VALUES ($placeId, $placeName, $userId, $description, 'new', $photoName, $contentType, $photoData, $createdAt);
                """;
            command.Parameters.AddWithValue("$placeId", placeId);
            command.Parameters.AddWithValue("$placeName", place.Name);
            command.Parameters.AddWithValue("$userId", userId);
            command.Parameters.AddWithValue("$description", description.Trim());
            command.Parameters.AddWithValue("$photoName", photoData == null ? "" : Path.GetFileName(photoName));
            command.Parameters.AddWithValue("$contentType", photoData == null ? "" : photoContentType);
            command.Parameters.AddWithValue("$photoData", (object?)photoData ?? DBNull.Value);
            command.Parameters.AddWithValue("$createdAt", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            await command.ExecuteNonQueryAsync();
            return true;
        });
    }

    public async Task SetReportStatusAsync(int reportId, string status, bool isAdmin)
    {
        EnsureAdmin(isAdmin);
        if (status is not ("new" or "work" or "done"))
            throw new ArgumentException("Unknown report status.");

        await ExecuteWriteAsync(async connection =>
        {
            await using var command = connection.CreateCommand();
            command.CommandText = "UPDATE Reports SET Status = $status WHERE Id = $id;";
            command.Parameters.AddWithValue("$status", status);
            command.Parameters.AddWithValue("$id", reportId);
            return await command.ExecuteNonQueryAsync() == 1;
        });
    }

    public async Task<bool> ToggleFavoriteAsync(int userId, int placeId)
    {
        return await ExecuteWriteAsync(async connection =>
        {
            await using var check = connection.CreateCommand();
            check.CommandText = "SELECT COUNT(*) FROM Favorites WHERE UserId = $userId AND PlaceId = $placeId;";
            check.Parameters.AddWithValue("$userId", userId);
            check.Parameters.AddWithValue("$placeId", placeId);
            var exists = Convert.ToInt32(await check.ExecuteScalarAsync(), CultureInfo.InvariantCulture) > 0;

            await using var command = connection.CreateCommand();
            command.CommandText = exists
                ? "DELETE FROM Favorites WHERE UserId = $userId AND PlaceId = $placeId;"
                : "INSERT INTO Favorites (UserId, PlaceId) VALUES ($userId, $placeId);";
            command.Parameters.AddWithValue("$userId", userId);
            command.Parameters.AddWithValue("$placeId", placeId);
            await command.ExecuteNonQueryAsync();
            return !exists;
        });
    }

    public List<int> GetFavoritePlaceIds(int userId) =>
        _favorites.Where(favorite => favorite.UserId == userId).Select(favorite => favorite.PlaceId).ToList();

    public (string ContentType, byte[] Data)? GetReportPhoto(int reportId, int userId, bool isAdmin)
    {
        var report = Reports.FirstOrDefault(candidate => candidate.Id == reportId);
        if (report?.PhotoData == null || (!isAdmin && report.UserId != userId))
            return null;
        return (report.PhotoContentType, report.PhotoData);
    }

    async Task<T> ExecuteWriteAsync<T>(Func<SqliteConnection, Task<T>> operation)
    {
        await _writeGate.WaitAsync();
        try
        {
            await using var connection = await OpenConnectionAsync();
            var result = await operation(connection);
            await LoadCacheAsync(connection);
            return result;
        }
        finally
        {
            _writeGate.Release();
        }
    }

    async Task<SqliteConnection> OpenConnectionAsync()
    {
        var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync();
        return connection;
    }

    async Task LoadCacheAsync(SqliteConnection connection)
    {
        var places = new List<Place>();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT Id, Name, Category, Address, Latitude, Longitude, Features, FeaturesVerified FROM Places ORDER BY Id;";
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                var features = reader.GetInt32(6);
                places.Add(new Place
                {
                    Id = reader.GetInt32(0),
                    Name = reader.GetString(1),
                    Category = reader.GetString(2),
                    Address = reader.GetString(3),
                    Latitude = reader.GetDouble(4),
                    Longitude = reader.GetDouble(5),
                    F = Enumerable.Range(0, Cfg.Feat.Length).Select(index => (features & (1 << index)) != 0).ToArray(),
                    FeaturesVerified = reader.GetInt32(7) != 0
                });
            }
        }

        var users = new List<AppUser>();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT Id, Name, Email, PasswordHash, Role FROM Users ORDER BY Id;";
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                users.Add(new AppUser
                {
                    Id = reader.GetInt32(0),
                    Name = reader.GetString(1),
                    Email = reader.GetString(2),
                    PasswordHash = reader.GetString(3),
                    Role = reader.GetString(4)
                });
            }
        }

        var reviews = new List<Review>();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT r.Id, r.PlaceId, r.UserId, u.Name, r.Stars, r.Text, r.Approved, r.CreatedAt
                FROM Reviews r JOIN Users u ON u.Id = r.UserId
                ORDER BY r.CreatedAt DESC, r.Id DESC;
                """;
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                reviews.Add(new Review
                {
                    Id = reader.GetInt32(0),
                    PlaceId = reader.GetInt32(1),
                    UserId = reader.GetInt32(2),
                    User = reader.GetString(3),
                    Stars = reader.GetInt32(4),
                    Text = reader.GetString(5),
                    Approved = reader.GetInt32(6) != 0,
                    CreatedAt = DateTimeOffset.Parse(reader.GetString(7), CultureInfo.InvariantCulture)
                });
            }
        }

        var reports = new List<Report>();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT r.Id, r.PlaceId, r.PlaceName, r.UserId, u.Name, r.Description, r.Status,
                       r.PhotoName, r.PhotoContentType, r.PhotoData, r.CreatedAt
                FROM Reports r JOIN Users u ON u.Id = r.UserId
                ORDER BY r.CreatedAt DESC, r.Id DESC;
                """;
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                reports.Add(new Report
                {
                    Id = reader.GetInt32(0),
                    PlaceId = reader.GetInt32(1),
                    Place = reader.GetString(2),
                    UserId = reader.GetInt32(3),
                    User = reader.GetString(4),
                    Desc = reader.GetString(5),
                    Status = reader.GetString(6),
                    PhotoName = reader.GetString(7),
                    PhotoContentType = reader.GetString(8),
                    PhotoData = reader.IsDBNull(9) ? null : (byte[])reader[9],
                    CreatedAt = DateTimeOffset.Parse(reader.GetString(10), CultureInfo.InvariantCulture)
                });
            }
        }

        var favorites = new HashSet<(int UserId, int PlaceId)>();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT UserId, PlaceId FROM Favorites;";
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
                favorites.Add((reader.GetInt32(0), reader.GetInt32(1)));
        }

        Places = places;
        Users = users;
        Reviews = reviews;
        Reports = reports;
        _favorites = favorites;
    }

    static async Task<int> ScalarIntAsync(SqliteConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt32(await command.ExecuteScalarAsync(), CultureInfo.InvariantCulture);
    }

    static async Task InsertPlaceAsync(SqliteConnection connection, Place place)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO Places (Name, Category, Address, Latitude, Longitude, Features, FeaturesVerified)
            VALUES ($name, $category, $address, $latitude, $longitude, $features, $verified);
            """;
        AddPlaceParameters(command, place);
        await command.ExecuteNonQueryAsync();
    }

    static void AddPlaceParameters(SqliteCommand command, Place place)
    {
        command.Parameters.AddWithValue("$name", place.Name.Trim());
        command.Parameters.AddWithValue("$category", place.Category);
        command.Parameters.AddWithValue("$address", place.Address.Trim());
        command.Parameters.AddWithValue("$latitude", place.Latitude);
        command.Parameters.AddWithValue("$longitude", place.Longitude);
        command.Parameters.AddWithValue("$features", PackFeatures(place.F));
        command.Parameters.AddWithValue("$verified", place.FeaturesVerified ? 1 : 0);
    }

    static int PackFeatures(bool[] features)
    {
        var result = 0;
        for (var index = 0; index < Math.Min(features.Length, Cfg.Feat.Length); index++)
        {
            if (features[index])
                result |= 1 << index;
        }
        return result;
    }

    static void ValidatePlace(Place place)
    {
        if (string.IsNullOrWhiteSpace(place.Name) || string.IsNullOrWhiteSpace(place.Address))
            throw new ArgumentException("A place must have a name and address.");
        if (!Cfg.Cats.Contains(place.Category))
            throw new ArgumentException("Unknown place category.");
        if (place.Latitude < MinLatitude || place.Latitude > MaxLatitude ||
            place.Longitude < MinLongitude || place.Longitude > MaxLongitude)
            throw new ArgumentException("The coordinates must be within Qyzylorda city.");
        if (place.F.Length != Cfg.Feat.Length)
            throw new ArgumentException("The place accessibility features are invalid.");
    }

    static bool IsSupportedImage(string contentType, byte[] data)
    {
        if (data.Length < 12)
            return false;

        return contentType switch
        {
            "image/jpeg" => data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF,
            "image/png" => data.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }),
            "image/webp" => data.AsSpan(0, 4).SequenceEqual("RIFF"u8) && data.AsSpan(8, 4).SequenceEqual("WEBP"u8),
            _ => false
        };
    }

    static AppUser PublicUser(AppUser user) => new()
    {
        Id = user.Id,
        Name = user.Name,
        Email = user.Email,
        Role = user.Role
    };

    static void EnsureAdmin(bool isAdmin)
    {
        if (!isAdmin)
            throw new UnauthorizedAccessException("Administrator access is required.");
    }

    static List<Place> InitialPlaces() => new()
    {
        new() { Name = "Қалалық аурухана", Category = "hospital", Address = "Абуов көшесі, Қызылорда", Latitude = 44.8422213, Longitude = 65.4821622 },
        new() { Name = "№136 мектеп", Category = "school", Address = "С. Романов көшесі, 35, Қызылорда", Latitude = 44.8517624, Longitude = 65.4699028 },
        new() { Name = "ARAY CITY MALL", Category = "mall", Address = "Назарбаев даңғылы, 13А, Қызылорда", Latitude = 44.8061845, Longitude = 65.5190117 },
        new() { Name = "Шұғыла кафесі", Category = "cafe", Address = "Бұхарбай батыр көшесі, 34, Қызылорда", Latitude = 44.8327596, Longitude = 65.5316696 },
        new() { Name = "Қызылорда облыстық әкімдігі", Category = "gov", Address = "Сұлтан Бейбарыс көшесі, 1, Қызылорда", Latitude = 44.7869729, Longitude = 65.5157686 },
        new() { Name = "Қалалық перзентхана", Category = "hospital", Address = "Бөкейхан көшесі, 60, Қызылорда", Latitude = 44.8213934, Longitude = 65.5190771 }
    };
}
