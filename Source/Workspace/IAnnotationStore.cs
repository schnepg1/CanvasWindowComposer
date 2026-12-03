namespace CanvasDesktop.Workspace;

/// <summary>
/// Persists the annotation document after a workspace or agent operation changes it.
/// Implemented by the overlay annotation store; the workspace only needs the save call.
/// </summary>
internal interface IAnnotationStore
{
    bool Save();
}
