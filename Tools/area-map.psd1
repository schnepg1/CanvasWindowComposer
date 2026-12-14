# Area -> source roots and test folders. A changed path maps to an area by walking up to the
# nearest ancestor folder whose name is a key below. Add an area by adding a key with both lists.
@{
    Areas = @{
        Ai          = @{ Source = @('Source/Ai', 'Modules/Ai');      Tests = @('Tests/Ai', 'Tests/Ai/Module') }
        Application = @{ Source = @('Source/Application');           Tests = @('Tests/Application') }
        Artwork     = @{ Source = @('Source/Artwork');               Tests = @('Tests/Workspace') }
        Backgrounds = @{ Source = @('Source/Backgrounds');           Tests = @('Tests/Backgrounds') }
        CanvasView  = @{ Source = @('Modules/CanvasView');           Tests = @('Tests/CanvasView') }
        Core        = @{ Source = @('Source/Core');                  Tests = @('Tests/Core') }
        Dictation   = @{ Source = @('Modules/Dictation');            Tests = @('Tests/Dictation') }
        Kanban      = @{ Source = @('Modules/Kanban');               Tests = @('Tests/Kanban', 'Tests/Workspace') }
        Overlays    = @{ Source = @('Source/Overlays');              Tests = @('Tests/Overlays') }
        System      = @{ Source = @('Source/System');                Tests = @('Tests/System') }
        Workspace   = @{ Source = @('Source/Workspace');             Tests = @('Tests/Workspace') }
    }
}
