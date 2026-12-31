using Vice;

sealed class JournalKeys
{
    readonly string[] bindings;
    public int Current => bindings.Length - 1;

    public JournalKeys(Secrets keys)
    {
        PublicPins[] history = keys.History?.Generations ?? [keys.Pins];
        bindings = new string[history.Length];
        for (var i = 0; i < history.Length; i++)
        {
            var pins = history[i];
            var group = $"{pins.Pass}.{pins.News}.{pins.Servers}";
            // Generation zero preserves existing backups byte for byte.
            bindings[i] = i == 0 ? group : Tokens.Hash($"{keys.History!.Root}:{bindings[i - 1]}:{group}");
        }
    }

    public int Generation(string mac)
    {
        int split = mac.IndexOf('.');
        if (split == -1) return 0;
        if (!int.TryParse(mac.AsSpan(0, split), out var n) || n < 1 || n > Current)
            throw new InvalidOperationException("Database and journal do not match");
        return n;
    }

    public string Sign(Secrets keys, int generation, long seq, long epoch, string previous, string body)
    {
        var digest = keys.Mac($"journal:{bindings[generation]}:{seq}:{epoch}:{previous}:{body}");
        return generation == 0 ? digest : $"{generation}.{digest}";
    }
}
