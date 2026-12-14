/// <summary>A person the test server can sign in, as a scenario file describes them.</summary>
internal sealed record TestUser(string Username, string Password, string Subject, string? Name, string? Email);
