using System.ComponentModel.DataAnnotations;

public record Order(int Id, string OwnerId, string Item, int Quantity);

/// <summary>
/// What a caller may send when creating an order. Nothing else is accepted: the owner is never part
/// of the body, it comes from the token. An [ApiController] answers 400 for a body that breaks these rules.
/// </summary>
public record NewOrder([Required, StringLength(100)] string Item, [Range(1, 100)] int Quantity);

/// <summary>Orders in memory, to keep the example short. A real API uses a database.</summary>
public sealed class OrderStore
{
    private readonly List<Order> _orders =
    [
        new(1, "1", "Keyboard", 1),   // owners are the "sub" of the identity server's users: 1 is alice, 2 is bob
        new(2, "1", "Monitor", 2),
        new(3, "2", "Mouse", 5),
    ];
    private int _nextId = 4;

    public IReadOnlyList<Order> All() { lock (_orders) return [.. _orders]; }

    public IReadOnlyList<Order> ForOwner(string ownerId) { lock (_orders) return [.. _orders.Where(o => o.OwnerId == ownerId)]; }

    public Order? Find(int id) { lock (_orders) return _orders.FirstOrDefault(o => o.Id == id); }

    public Order Add(string ownerId, NewOrder order)
    {
        lock (_orders)
        {
            var created = new Order(_nextId++, ownerId, order.Item, order.Quantity);
            _orders.Add(created);
            return created;
        }
    }

    public bool Remove(int id) { lock (_orders) return _orders.RemoveAll(o => o.Id == id) > 0; }
}
