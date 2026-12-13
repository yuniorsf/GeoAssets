using GeoAssets.Core.Models;

namespace GeoAssets.MAUI.Services.FieldWork;

/// <summary>XD01-668: the pole <see cref="PoleCensusPoleLookup"/> found, and where.</summary>
internal sealed record PoleCensusPoleLookupResult(GeoFeature? Pole, PoleCensusPoleLookupOutcome Outcome);
