namespace GeoAssets.Tools.GlyphBuilder.Tests.Support;

/// <summary>Two <c>build</c> runs of the repository's font: where each wrote its stack, and the first's exit code and output.</summary>
internal sealed record BuiltGlyphRuns(string FirstStack, string SecondStack, int FirstExitCode, string FirstOutput);
