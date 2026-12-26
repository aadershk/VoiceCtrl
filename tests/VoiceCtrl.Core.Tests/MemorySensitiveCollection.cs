namespace VoiceCtrl.Core.Tests;

/// <summary>
/// Tests that measure the managed heap. The heap is the whole process's, so they run on their own,
/// after the parallel tests: other tests allocating at the same time made the soak test's
/// "memory stays flat" check fail at random (seen in ticket 28).
/// </summary>
[CollectionDefinition("MemorySensitive", DisableParallelization = true)]
public sealed class MemorySensitiveCollection;
