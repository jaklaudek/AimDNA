namespace AimDNA.Starter;

public readonly record struct KeyboardFrame(
    long TimestampQpc,
    ushort VKey,
    byte State);
