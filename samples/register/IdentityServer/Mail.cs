/// <summary>
/// Stands in for sending email: each message is printed here and kept for the page /dev/outbox.
/// A real server hands it to an email service. Delete /dev/outbox then.
/// </summary>
public static class Mail
{
    public record Message(DateTime At, string To, string Subject, string Body);

    public static List<Message> Sent { get; } = [];

    public static void Send(string to, string subject, string body)
    {
        lock (Sent)
            Sent.Insert(0, new Message(DateTime.Now, to, subject, body));
        Console.WriteLine($"--- Email to {to}: {subject}\n{body}\n---");
    }
}
