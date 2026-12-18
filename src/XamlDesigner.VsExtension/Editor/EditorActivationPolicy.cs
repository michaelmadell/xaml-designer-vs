using XamlDesigner.Contracts.Extensibility;

namespace XamlDesigner.VsExtension.Editor;

/// <summary>
/// Determines whether the XAML Visual Designer should activate for a given Visual Studio project context.
/// </summary>
public static class EditorActivationPolicy
{
    /// <summary>
    /// Resolves the first registered <see cref="IXamlFrameworkProvider"/> that supports <paramref name="context"/>,
    /// or returns <see langword="null"/> when the designer is disabled or no provider handles the project.
    /// </summary>
    public static IXamlFrameworkProvider? ResolveProvider(
        ProjectContext? context,
        bool enableDefaultDesigner,
        IReadOnlyList<IXamlFrameworkProvider>? providers)
    {
        if (!enableDefaultDesigner || context is null || providers is null || providers.Count == 0)
        {
            return null;
        }

        for (var i = 0; i < providers.Count; i++)
        {
            var provider = providers[i];
            if (provider is not null && provider.CanHandleProject(context))
            {
                return provider;
            }
        }

        return null;
    }
}
