using System.Net.Mail;

/// <summary>What a new account must satisfy. Each message names the field it belongs to.</summary>
public static class Checks
{
    // A real server checks a list of millions, such as the Pwned Passwords range service.
    private static readonly HashSet<string> Common =
    [
        "passwordpassword", "password1234", "password12345", "password123456", "123456789012",
        "1234567890123", "qwertyuiopas", "letmein123456", "iloveyou12345", "welcome12345", "changeme1234",
    ];

    public static Dictionary<string, string> Registration(string name, string email, string password)
    {
        var errors = new Dictionary<string, string>();

        if (name.Trim().Length is 0 or > 100)
            errors["name"] = "Enter your name (up to 100 characters).";

        email = email.Trim();
        if (email.Length > 254 || !MailAddress.TryCreate(email, out var address) || address.Address != email || !address.Host.Contains('.'))
            errors["email"] = "Enter a valid email address.";

        // Length beats rules like "one capital and one symbol", which people meet with Password1!.
        // The upper limit only stops someone sending a megabyte to be hashed, which is slow on purpose.
        if (password.Length < 12)
            errors["password"] = "Use at least 12 characters. A few unrelated words work well.";
        else if (password.Length > 128)
            errors["password"] = "Use at most 128 characters.";
        else if (Common.Contains(password.ToLowerInvariant()) || password.Equals(email, StringComparison.OrdinalIgnoreCase))
            errors["password"] = "That password is too easy to guess. Choose another.";

        return errors;
    }
}
