namespace Vice;

public sealed record Pass(Guid City, Guid Person, string PlayerKey, string CityKey,
    long Epoch, long Issued, long Expires)
{
    public const int LifetimeSeconds = 72 * 3600;
}

public sealed record News(Guid City, long Epoch, long After, long Next, string Ask, long Time, Notice[] Items);

public sealed record Notice(long Cursor, Guid Person, string Kind, long? Until, Guid? Deletion);

public sealed record Listing(Guid City, string Name, string CityKey, string Address, int Players, string Region);

public sealed record ServerList(long Time, long Epoch, Listing[] Items);
