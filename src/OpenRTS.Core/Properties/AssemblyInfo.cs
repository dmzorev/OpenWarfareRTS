using System.Runtime.CompilerServices;

// Snapshot archive and buffer are shared infrastructure, not gameplay rules.
[assembly: InternalsVisibleTo("OpenRTS.Gameplay")]
[assembly: InternalsVisibleTo("OpenRTS.Navigation")]
