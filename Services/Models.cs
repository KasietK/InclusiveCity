using System.ComponentModel.DataAnnotations.Schema;

namespace InclusiveCity;

public static class Cfg
{
    public static readonly string[] Feat = { "ramp", "lift", "park", "wc", "tactile", "door" };
    public static readonly string[] Cats = { "school", "hospital", "mall", "cafe", "gov" };
}

public class Place
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string Category { get; set; } = "school";
    public string Address { get; set; } = "";
    public double Latitude { get; set; }
    public double Longitude { get; set; }
    public bool[] F { get; set; } = new bool[6];
    public bool FeaturesVerified { get; set; }

    [NotMapped]
    public int Index => (int)Math.Round(F.Count(feature => feature) * 100.0 / Cfg.Feat.Length);
}

public class Review
{
    public int Id { get; set; }
    public int PlaceId { get; set; }
    public int UserId { get; set; }
    public int Stars { get; set; }
    public string User { get; set; } = "";
    public string Text { get; set; } = "";
    public bool Approved { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public class Report
{
    public int Id { get; set; }
    public int PlaceId { get; set; }
    public string Place { get; set; } = "";
    public int UserId { get; set; }
    public string Desc { get; set; } = "";
    public string User { get; set; } = "";
    public string Status { get; set; } = "new";
    public string PhotoName { get; set; } = "";
    public string PhotoContentType { get; set; } = "";
    public byte[]? PhotoData { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public class AppUser
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string Email { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    public string Role { get; set; } = "user";
}
