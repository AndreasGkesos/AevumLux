public record User(string Id, string Name, string Username, string Password, string? Role = null);

/// <summary>
/// Two test users, in code to keep the example short. A real system keeps users in a database and
/// stores only password hashes: use ASP.NET Core Identity. Alice is an administrator.
/// </summary>
public static class Users
{
    private static readonly User[] All =
    [
        new("1", "Alice Example", "alice", "alice-password", Role: "admin"),
        new("2", "Bob Example", "bob", "bob-password"),
    ];

    public static User? Find(string username, string password) =>
        All.FirstOrDefault(u => u.Username == username && u.Password == password);

    public static User? FindById(string? id) => All.FirstOrDefault(u => u.Id == id);
}
