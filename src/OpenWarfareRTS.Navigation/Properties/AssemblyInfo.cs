using System.Runtime.CompilerServices;

// Gameplay integrates the movement tick with ECS, map revisions and runtime snapshots.
// NavigationModuleChecks checks for direct use of low-level route algorithms.
[assembly: InternalsVisibleTo("OpenWarfareRTS.Gameplay")]
[assembly: InternalsVisibleTo("OpenWarfareRTS.Headless")]
