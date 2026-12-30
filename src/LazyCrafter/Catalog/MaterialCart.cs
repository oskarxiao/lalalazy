using LazyCrafter.Core;

namespace LazyCrafter.Catalog;

/// <summary>
/// The cart's materials without a recipe (<see cref="ExtraMaterial"/>). Edited from the UI thread, read from any: the list
/// is replaced as a whole. <paramref name="changed"/> runs after every edit, on the thread that made it.
/// </summary>
public sealed class MaterialCart(IEnumerable<ExtraMaterial> saved, Action changed)
{
    public const int MaxQuantity = 9999;

    private readonly object _lock = new();
    private volatile IReadOnlyList<ExtraMaterial> _items = new ExtraTargets(saved).Items;

    public IReadOnlyList<ExtraMaterial> Items => _items;

    public int Quantity(uint itemId) => _items.FirstOrDefault(i => i.ItemId == itemId)?.Quantity ?? 0;

    public void Add(uint itemId, int quantity)
    {
        if (quantity > 0) Edit(itemId, now => now + quantity);
    }

    /// <summary>0 or less removes it.</summary>
    public void Set(uint itemId, int quantity) => Edit(itemId, _ => quantity);

    public void Clear()
    {
        lock (_lock)
        {
            if (_items.Count == 0) return;
            _items = [];
        }
        changed();
    }

    private void Edit(uint itemId, Func<int, int> quantity)
    {
        lock (_lock)
        {
            var list = _items.ToList();
            var at = list.FindIndex(i => i.ItemId == itemId);
            var next = Math.Clamp(quantity(at < 0 ? 0 : list[at].Quantity), 0, MaxQuantity);
            if (at < 0 && next == 0) return;
            if (at < 0) list.Add(new ExtraMaterial(itemId, next));
            else if (next == 0) list.RemoveAt(at);
            else list[at] = new ExtraMaterial(itemId, next);
            _items = list;
        }
        changed();
    }
}
