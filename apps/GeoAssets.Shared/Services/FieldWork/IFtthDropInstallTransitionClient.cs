namespace GeoAssets.Shared.Services.FieldWork;

/// <summary>
/// XD01-653: the FTTH drop-install transition route (<c>/api/field-service/isp/ftth-drop-install/{id}/transition</c>), which
/// the device's queued FTTH checklist actions are replayed through — never the field-work route, which would skip the
/// OPM-budget and evidence-photo guards and the activation webhook. Same contract as <see cref="IFieldWorkTransitionClient"/>.
/// </summary>
public interface IFtthDropInstallTransitionClient : IFieldWorkTransitionClient;
