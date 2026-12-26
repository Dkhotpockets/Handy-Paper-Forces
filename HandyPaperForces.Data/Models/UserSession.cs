using System;

namespace HandyPaperForces.Models;

/// <summary>Persistent "Keep me logged in" session backed by a random token (stored hashed in SQLite
/// and encrypted per Windows user via DPAPI on the local machine).</summary>
public class UserSession
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public User? User { get; set; }
    public string TokenHash { get; set; } = "";
    public string MachineName { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime ExpiresAt { get; set; }
    public bool Revoked { get; set; }
}
