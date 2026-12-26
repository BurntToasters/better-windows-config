using Bwc.Core;
using Bwc.Scm;
using Bwc.UI.Dialogs;
using Bwc.UI.Tree;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using static Bwc.Services.Properties.ServicePropertiesControls;

namespace Bwc.Services.Properties;

/// <summary>The dependency trees from the Services Dependencies extension RT_DIALOG 101.</summary>
internal sealed class ServicePropertiesDependenciesPage
{
    private readonly ServicePropertiesSheet _sheet;
    private readonly IServiceManager _serviceManager;
    private readonly ServicePropertiesData _data;
    private readonly DenseTree _prerequisites;
    private readonly DenseTree _dependents;
    private readonly TextBlock _serviceNameHeading;
    private readonly TextBlock _prerequisitesLabel;
    private readonly TextBlock _dependentsLabel;
    private int _generation;
    private bool _active;
    private bool _prerequisitesLoaded;
    private bool _dependentsLoaded;

    internal ServicePropertiesDependenciesPage(ServicePropertiesSheet sheet, IServiceManager serviceManager, ServicePropertiesData data)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        _sheet = sheet;
        _serviceManager = serviceManager ?? throw new ArgumentNullException(nameof(serviceManager));
        _data = data ?? throw new ArgumentNullException(nameof(data));
        _prerequisites = sheet.RequireSheetControl<DenseTree>("ServicesDependenciesPrerequisites");
        _dependents = sheet.RequireSheetControl<DenseTree>("ServicesDependenciesDependents");
        _serviceNameHeading = sheet.RequireSheetControl<TextBlock>("ServicesDependenciesEmptyText");
        _prerequisitesLabel = sheet.RequireSheetControl<TextBlock>("ServicesDependenciesPrerequisitesLabel");
        _dependentsLabel = sheet.RequireSheetControl<TextBlock>("ServicesDependenciesDependentsLabel");
        _prerequisites.ExpandFailed += OnExpandFailed;
        _dependents.ExpandFailed += OnExpandFailed;
        _sheet.Closed += (_, _) => _generation++;
        SetServiceHeading(data.Service.DisplayName);
    }

    internal void Activate()
    {
        _active = true;
        if (!_prerequisitesLoaded || !_dependentsLoaded)
        {
            LoadDirectNodesAsync(++_generation).Forget("Services dependencies");
        }
    }

    internal void Deactivate()
    {
        _active = false;
        _generation++;
    }

    internal static ClassicDialogDefinition Template(ServicePropertiesData data) => new(
        "Dependencies",
        "wbem/ServDeps.dll.mui RT_DIALOG 101",
        252,
        218,
        [
            Control(ClassicControlKind.Label, 1007, "ServicesDependenciesOverview", ServicePropertiesStrings.Get("DependenciesOverview"), 7, 7, 241, 24, wrapText: true),
            Control(ClassicControlKind.Label, 1009, "ServicesDependenciesEmptyText", LiteralText(data.Service.DisplayName), 7, 38, 241, 12),
            Control(ClassicControlKind.Label, 1006, "ServicesDependenciesPrerequisitesLabel", ServicePropertiesStrings.Get("DependenciesPrerequisites"), 7, 53, 241, 11),
            Control(ClassicControlKind.Tree, 1003, "ServicesDependenciesPrerequisites", PlainName("DependenciesPrerequisites"), 7, 64, 241, 68, tabStop: true),
            Control(ClassicControlKind.Label, 1005, "ServicesDependenciesDependentsLabel", ServicePropertiesStrings.Get("DependenciesDependents"), 7, 140, 241, 10),
            Control(ClassicControlKind.Tree, 1004, "ServicesDependenciesDependents", PlainName("DependenciesDependents"), 7, 150, 241, 68, tabStop: true),
        ])
    {
        FontFace = ClassicDialogMetrics.TemplateFontFace,
        FontPointSize = 8,
    };

    private async Task LoadDirectNodesAsync(int generation)
    {
        // A tree that was read stays. The other one is read again on every visit until it succeeds.
        DirectNodeResult? prerequisites = _prerequisitesLoaded ? null : await Task.Run(ReadDirectPrerequisites);
        DirectNodeResult? dependents = _dependentsLoaded ? null : await Task.Run(ReadDirectDependents);
        if (generation != _generation)
        {
            return;
        }

        if (prerequisites?.Nodes is { } prerequisiteNodes)
        {
            SetTreeContent(_prerequisites, _prerequisitesLabel, prerequisiteNodes);
            _prerequisitesLoaded = true;
        }

        if (dependents?.Nodes is { } dependentNodes)
        {
            SetTreeContent(_dependents, _dependentsLabel, dependentNodes);
            _dependentsLoaded = true;
        }

        string[] errors = new[] { prerequisites, dependents }
            .Where(result => result?.Error is not null)
            .Select(result => ReadErrorText(result!.ServiceName, result.Error!))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (errors.Length > 0)
        {
            await _sheet.ShowPropertiesMessageAsync(string.Join(Environment.NewLine, errors), "ServicesPropertiesErrorText");
        }
    }

    private DirectNodeResult ReadDirectPrerequisites()
    {
        string serviceName = _data.Service.ServiceName;
        try
        {
            ServiceConfigurationRecord configuration = _data.Configuration ?? _serviceManager.GetConfiguration(serviceName);
            var roots = new List<TreeNode>();
            foreach (string dependency in configuration.Dependencies)
            {
                if (IsLoadOrderGroup(dependency))
                {
                    roots.Add(CreateGroupNode(dependency));
                    continue;
                }

                serviceName = dependency;
                ServiceConfigurationRecord child = _serviceManager.GetConfiguration(dependency);
                roots.Add(CreateNode(child.ServiceName, child.DisplayName, LoadPrerequisitesAsync));
            }

            return new DirectNodeResult(serviceName, roots, null);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return new DirectNodeResult(serviceName, null, exception);
        }
    }

    private DirectNodeResult ReadDirectDependents()
    {
        string serviceName = _data.Service.ServiceName;
        try
        {
            IReadOnlyList<ServiceRecord> records = _serviceManager.GetDependents(serviceName);
            var roots = DirectDependentsOf(serviceName, records)
                .Select(record => CreateNode(record.ServiceName, record.DisplayName, LoadDependentsAsync))
                .ToArray();
            return new DirectNodeResult(serviceName, roots, null);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return new DirectNodeResult(serviceName, null, exception);
        }
    }

    private static string ReadErrorText(string serviceName, Exception exception) => ServicePropertiesStrings.Format(
        "DependenciesReadFailed",
        serviceName,
        exception is ScmException error ? ServicePropertiesData.ErrorText(error) : exception.Message);

    private async Task<IReadOnlyList<TreeNode>> LoadPrerequisitesAsync(TreeNode node, CancellationToken cancellationToken)
    {
        if (node.Tag is not string serviceName)
        {
            return [];
        }

        ServiceConfigurationRecord configuration = await Task.Run(
            () => _serviceManager.GetConfiguration(serviceName, cancellationToken),
            cancellationToken);
        var children = new List<TreeNode>();
        foreach (string childServiceName in configuration.Dependencies)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (IsLoadOrderGroup(childServiceName))
            {
                children.Add(CreateGroupNode(childServiceName));
                continue;
            }

            ServiceConfigurationRecord child;
            try
            {
                child = await Task.Run(
                    () => _serviceManager.GetConfiguration(childServiceName, cancellationToken),
                    cancellationToken);
            }
            catch (ScmException exception)
            {
                throw new DependencyReadException(childServiceName, exception);
            }

            children.Add(CreateNode(child.ServiceName, child.DisplayName, LoadPrerequisitesAsync));
        }

        return children;
    }

    private async Task<IReadOnlyList<TreeNode>> LoadDependentsAsync(TreeNode node, CancellationToken cancellationToken)
    {
        if (node.Tag is not string serviceName)
        {
            return [];
        }

        IReadOnlyList<ServiceRecord> records = await Task.Run(
            () => DirectDependentsOf(serviceName, _serviceManager.GetDependents(serviceName, cancellationToken), cancellationToken),
            cancellationToken);
        return records
            .Select(record => CreateNode(record.ServiceName, record.DisplayName, LoadDependentsAsync))
            .ToArray();
    }

    /// <summary>
    /// The engine returns direct and indirect dependents. A level shows only the services whose own dependency
    /// list names its parent, compared without regard to case, so an indirect dependent appears under the one
    /// that names it.
    /// </summary>
    private IReadOnlyList<ServiceRecord> DirectDependentsOf(
        string parentName,
        IReadOnlyList<ServiceRecord> records,
        CancellationToken cancellationToken = default)
    {
        var direct = new List<ServiceRecord>(records.Count);
        foreach (ServiceRecord record in records)
        {
            cancellationToken.ThrowIfCancellationRequested();
            bool namesParent;
            try
            {
                namesParent = _serviceManager.GetConfiguration(record.ServiceName, cancellationToken).Dependencies
                    .Any(name => string.Equals(name, parentName, StringComparison.OrdinalIgnoreCase));
            }
            catch (ScmException)
            {
                // Some services refuse a configuration read. The dependent is listed, not hidden, and the rest stay.
                namesParent = true;
            }

            if (namesParent)
            {
                direct.Add(record);
            }
        }

        return direct;
    }

    private TreeNode CreateNode(string serviceName, string displayName, TreeNodeLoader loader)
    {
        var node = new TreeNode(displayName, hasChildren: true, loader: loader)
        {
            CanRename = false,
            Tag = serviceName,
        };
        return node;
    }

    private static TreeNode CreateGroupNode(string groupName) => new(groupName, hasChildren: false)
    {
        CanRename = false,
        Tag = groupName,
    };

    private static bool IsLoadOrderGroup(string dependency) => dependency.StartsWith("+", StringComparison.Ordinal);

    private void SetServiceHeading(string text)
    {
        _serviceNameHeading.Text = text;
        AutomationProperties.SetName(_serviceNameHeading, text);
    }

    private static void SetTreeContent(DenseTree tree, TextBlock heading, IReadOnlyList<TreeNode> nodes)
    {
        bool empty = nodes.Count == 0;
        if (empty)
        {
            tree.SetRoots([CreateEmptyNode()]);
        }
        else
        {
            tree.SetRoots(nodes);
        }

        heading.Opacity = empty ? 0.75 : 1.0;
    }

    private static TreeNode CreateEmptyNode() => new(ServicePropertiesStrings.Get("DependenciesEmpty"))
    {
        CanRename = false,
    };

    private static string PlainName(string key) =>
        ServicePropertiesStrings.Get(key).Replace("&", string.Empty, StringComparison.Ordinal);

    private static string LiteralText(string text) => text.Replace("&", "&&", StringComparison.Ordinal);

    private async void OnExpandFailed(object? sender, TreeNodeErrorEventArgs args)
    {
        if (!_active)
        {
            return;
        }

        Log.Warn($"Services dependency expansion failed ({args.Exception.GetType().Name}).");
        string message = args.Exception is DependencyReadException child
            ? ReadErrorText(child.ServiceName, child.InnerException!)
            : ReadErrorText(args.Node.Tag as string ?? args.Node.Name, args.Exception);
        try
        {
            await _sheet.ShowPropertiesMessageAsync(message, "ServicesPropertiesErrorText");
        }
        catch (Exception displayException) when (displayException is not OutOfMemoryException)
        {
            Log.Warn($"Services dependency error message could not be shown ({displayException.GetType().Name}).");
        }
    }

    private sealed record DirectNodeResult(string ServiceName, IReadOnlyList<TreeNode>? Nodes, Exception? Error);

    /// <summary>Carries the name of the child whose read failed, because the tree reports only the expanded node.</summary>
    private sealed class DependencyReadException(string serviceName, ScmException inner) : Exception(inner.Message, inner)
    {
        internal string ServiceName { get; } = serviceName;
    }
}
