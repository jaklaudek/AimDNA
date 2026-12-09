namespace AimDNA.Starter;

public readonly record struct MouseFrame(
    long Sequence,
    long TimestampQpc,
    long EpochMs,
    int DeltaX,
    int DeltaY,
    ushort ButtonFlags,
    ushort ButtonData);
