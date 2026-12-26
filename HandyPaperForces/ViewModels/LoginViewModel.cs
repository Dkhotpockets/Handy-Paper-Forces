using System.Linq;
using HandyPaperForces.Data;
using HandyPaperForces.Models;
using HandyPaperForces.Services;

namespace HandyPaperForces.ViewModels;

public class LoginViewModel : ViewModelBase
{
    /// <summary>True when no user accounts exist yet -- the window switches to "create the first admin account" mode.</summary>
    public bool IsFirstRun { get; }

    private string _username = "";
    public string Username { get => _username; set => Set(ref _username, value); }

    private string _errorText = "";
    public string ErrorText { get => _errorText; set => Set(ref _errorText, value); }

    public LoginViewModel()
    {
        using var db = new AppDbContext();
        IsFirstRun = !db.Users.Any();
    }

    /// <summary>Set by <see cref="TryLogin"/> when the password that was just used is shorter than
    /// the current minimum; the login window then asks for a new one before letting them in.</summary>
    public bool MustChangePassword { get; private set; }

    /// <summary>Returns the logged-in user, or null if the credentials didn't match or the
    /// account is locked after too many wrong tries.</summary>
    public User? TryLogin(string password)
    {
        MustChangePassword = false;
        var now = System.DateTime.Now;
        using var db = new AppDbContext();
        var name = Username.Trim().ToLowerInvariant();
        var user = db.Users.FirstOrDefault(u => u.Username.ToLower() == name && u.Active);

        if (user == null)
        {
            if (AuthService.UnknownUserLockedUntil(name, now) is System.DateTime u0)
            {
                ErrorText = AuthService.LockedMessage(u0, now);
                return null;
            }
            // Equalize response timing with a dummy PBKDF2 derivation so valid usernames cannot be enumerated.
            AuthService.VerifyDummy(password);
            AuthService.UnknownUserFailed(name, now);
            ErrorText = AuthService.UnknownUserLockedUntil(name, now) is System.DateTime u1
                ? AuthService.LockedMessage(u1, now)
                : "Incorrect username or password.";
            return null;
        }

        if (user.LockedUntil is System.DateTime until && until > now)
        {
            ErrorText = AuthService.LockedMessage(until, now);
            return null;
        }

        if (!AuthService.VerifyPassword(password, user.PasswordHash))
        {
            user.FailedLogins++;
            var span = AuthService.LockoutFor(user.FailedLogins);
            user.LockedUntil = span > System.TimeSpan.Zero ? now + span : null;
            db.SaveChanges();
            if (user.FailedLogins == AuthService.MaxFailures)
                AppDbContext.LogActivity(user.Username, $"Account locked after {AuthService.MaxFailures} wrong passwords");
            ErrorText = user.LockedUntil is System.DateTime lu
                ? AuthService.LockedMessage(lu, now)
                : "Incorrect username or password.";
            return null;
        }

        user.FailedLogins = 0;
        user.LockedUntil = null;
        if (AuthService.NeedsRehash(user.PasswordHash))
        {
            user.PasswordHash = AuthService.HashPassword(password); // upgrade to the stronger hash
            db.SuppressTracking = true; // same password, just stored more strongly -- no log line
        }
        user.LastLoginAt = now;
        db.SaveChanges();
        MustChangePassword = AuthService.IsWeak(password);
        return user;
    }

    /// <summary>Sets a new password for a signed-in user after verifying their current password. Returns an error message or null.</summary>
    public static string? ChangePassword(int userId, string currentPassword, string password, string confirmPassword)
    {
        if (AuthService.PasswordProblem(password) is string bad) return bad;
        if (password != confirmPassword) return "Passwords don't match.";
        if (password == currentPassword) return "Pick a password different from the old one.";
        using var db = new AppDbContext();
        var user = db.Users.Find(userId);
        if (user == null || !user.Active) return "That account no longer exists.";
        if (!AuthService.VerifyPassword(currentPassword, user.PasswordHash))
            return "Current password is incorrect.";
        user.PasswordHash = AuthService.HashPassword(password);
        user.FailedLogins = 0;
        user.LockedUntil = null;
        foreach (var s in db.UserSessions.Where(s => s.UserId == user.Id && !s.Revoked).ToList())
            s.Revoked = true;
        db.SaveChanges();
        return null;
    }

    /// <summary>Creates a cryptographically random remembered session (30 days) stored hashed in SQLite
    /// and encrypted per Windows user via DPAPI.</summary>
    public static void CreateRememberedSession(int userId)
    {
        RevokeCurrentRememberedSession();
        var token = AuthService.CreateSessionToken();
        var hash = AuthService.HashToken(token);
        var now = System.DateTime.Now;
        using (var db = new AppDbContext { SuppressTracking = true })
        {
            // Prune expired/revoked sessions for this machine.
            var stale = db.UserSessions.Where(s => s.ExpiresAt < now || s.Revoked).ToList();
            if (stale.Count > 0) db.UserSessions.RemoveRange(stale);
            db.UserSessions.Add(new UserSession
            {
                UserId = userId,
                TokenHash = hash,
                MachineName = AppDbContext.MachineName,
                CreatedAt = now,
                ExpiresAt = now.AddDays(30),
                Revoked = false,
            });
            db.SaveChanges();
        }
        AppConfig.SetRememberedSessionToken(token);
    }

    /// <summary>Resumes a remembered session if the DPAPI token matches a non-revoked, non-expired DB session
    /// for an active, unlocked user on this machine.</summary>
    public static User? TryResumeRememberedSession()
    {
        var token = AppConfig.GetRememberedSessionToken();
        if (string.IsNullOrWhiteSpace(token)) return null;
        try
        {
            var hash = AuthService.HashToken(token);
            var now = System.DateTime.Now;
            using var db = new AppDbContext { SuppressTracking = true };
            var session = db.UserSessions.FirstOrDefault(s =>
                s.TokenHash == hash && !s.Revoked && s.ExpiresAt > now && s.MachineName == AppDbContext.MachineName);
            if (session == null) { AppConfig.ClearRememberedUser(); return null; }
            var user = db.Users.FirstOrDefault(u => u.Id == session.UserId && u.Active);
            if (user == null || (user.LockedUntil is System.DateTime lu && lu > now))
            {
                session.Revoked = true;
                db.SaveChanges();
                AppConfig.ClearRememberedUser();
                return null;
            }
            user.LastLoginAt = now;
            db.SaveChanges();
            return user;
        }
        catch
        {
            AppConfig.ClearRememberedUser();
            return null;
        }
    }

    /// <summary>Revokes the current machine's remembered session in SQLite and deletes the local token file.</summary>
    public static void RevokeCurrentRememberedSession()
    {
        var token = AppConfig.GetRememberedSessionToken();
        AppConfig.ClearRememberedUser();
        if (string.IsNullOrWhiteSpace(token)) return;
        try
        {
            var hash = AuthService.HashToken(token);
            using var db = new AppDbContext { SuppressTracking = true };
            var session = db.UserSessions.FirstOrDefault(s => s.TokenHash == hash && !s.Revoked);
            if (session != null) { session.Revoked = true; db.SaveChanges(); }
        }
        catch { }
    }

    /// <summary>First-run only: creates the initial Admin account atomically inside a write transaction.</summary>
    public User? CreateFirstAdmin(string password, string confirmPassword)
    {
        if (string.IsNullOrWhiteSpace(Username))
        {
            ErrorText = "Please choose a username.";
            return null;
        }
        if (AuthService.PasswordProblem(password) is string bad)
        {
            ErrorText = bad;
            return null;
        }
        if (password != confirmPassword)
        {
            ErrorText = "Passwords don't match.";
            return null;
        }

        return AppDbContext.Batch(() =>
        {
            using var db = new AppDbContext();
            if (db.Users.Any())
            {
                ErrorText = "An admin account was already created on another PC. Please sign in instead.";
                return null;
            }
            var user = new User
            {
                Username = Username.Trim(),
                PasswordHash = AuthService.HashPassword(password),
                Role = "Admin",
                Active = true,
                LastLoginAt = System.DateTime.Now
            };
            db.Users.Add(user);
            db.SaveChanges();
            return user;
        });
    }
}
