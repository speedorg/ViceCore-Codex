switch (args)
{
    case ["keysets"]: Keysets.Run(); break;
    case ["servers"]: Integration.Servers(); break;
    case ["verify"]: Integration.Run(); break;
    default: throw new ArgumentException("Expected keysets, servers or verify.");
}
