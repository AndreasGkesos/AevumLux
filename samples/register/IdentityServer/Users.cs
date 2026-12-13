using System.Collections.Concurrent;
using Microsoft.AspNetCore.Identity;

public class User
{
    public string Id { get; init; } = Guid.NewGuid().ToString();
    public string Name { get; init; } = "";
    public string Email { get; init; } = "";
    public string PasswordHash { get; init; } = "";
    public bool EmailConfirmed { get; set; }
}

/// <summary>
/// Accounts, kept in memory to keep the example short. A real system keeps them in a database:
/// use ASP.NET Core Identity, which also does everything in this file.
/// </summary>
public static class Users
{
    private static readonly ConcurrentDictionary<string, User> ByEmail = new();
    private static readonly PasswordHasher<User> Hasher = new();

    // Checked when the email is unknown, so "no such account" takes as long as "wrong password".
    private static readonly string DummyHash = Hasher.HashPassword(new User(), "not-a-real-password");

    /// <summary>Capitals and spaces must not make a second account: Alice@Example.com is alice@example.com.</summary>
    public static string Normalize(string email) => email.Trim().ToLowerInvariant();

    /// <summary>Null when the email already has an account.</summary>
    public static User? Create(string name, string email, string password)
    {
        var user = new User { Name = name.Trim(), Email = Normalize(email) };
        // The password is never stored, only a salted hash that can't be turned back into it.
        var withHash = new User { Id = user.Id, Name = user.Name, Email = user.Email, PasswordHash = Hasher.HashPassword(user, password) };
        return ByEmail.TryAdd(withHash.Email, withHash) ? withHash : null;
    }

    public static User? FindByEmail(string email) => ByEmail.GetValueOrDefault(Normalize(email));

    public static User? FindById(string? id) => ByEmail.Values.FirstOrDefault(u => u.Id == id);

    /// <summary>The user when the password is right, otherwise null. Does the same work either way.</summary>
    public static User? Check(string email, string password)
    {
        var user = FindByEmail(email);
        var result = Hasher.VerifyHashedPassword(user ?? new User(), user?.PasswordHash ?? DummyHash, password);
        return user is not null && result != PasswordVerificationResult.Failed ? user : null;
    }
}
