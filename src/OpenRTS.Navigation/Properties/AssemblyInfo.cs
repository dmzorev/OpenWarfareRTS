using System.Runtime.CompilerServices;

// Temporary extraction bridge: Gameplay still consumes legacy internal navigation APIs.
// Narrow this to a public facade after the zone/portal model replaces the current planner.
[assembly: InternalsVisibleTo("OpenRTS.Gameplay")]
[assembly: InternalsVisibleTo("OpenRTS.Headless")]
