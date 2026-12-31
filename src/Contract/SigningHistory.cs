
namespace Vice;

public sealed record PublicPins(string Pass, string News, string Servers);

public sealed record SigningHistory(string Root, PublicPins[] Generations)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public PublicPins Current => Generations[^1];

    // Persist the accepted signed document and supply it again on every update.
    public static SigningHistory Verify(string root, string document, string? previous = null)
    {
        using var verifier = Signed.Public(root);
        var history = Signed.Read<SigningHistory>(verifier, "keyset", document);
        if (history.Root != root || history.Generations is not { Length: >= 2 and <= 512 })
            throw new FormatException("wrong-keyset");
        var seen = new HashSet<string> { root };
        foreach (var pins in history.Generations)
        {
            if (pins == null) throw new FormatException("wrong-keyset");
            foreach (var value in new[] { pins.Pass, pins.News, pins.Servers })
            {
                if (!seen.Add(value)) throw new FormatException("reused-key");
                Signed.Public(value).Dispose();
            }
        }
        if (previous != null)
        {
            var old = Verify(root, previous);
            if (!history.Generations.Take(old.Generations.Length).SequenceEqual(old.Generations))
                throw new FormatException("stale-or-forked-keyset");
        }
        return history;
    }
}
