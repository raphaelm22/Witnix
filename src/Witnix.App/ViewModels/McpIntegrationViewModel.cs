using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Witnix.App.Localization;
using Witnix.Core.Integrations;

namespace Witnix.App.ViewModels;

/// Settings > Integrations (MCP): registers Witnix.Mcp.exe in the AI tools found on this computer.
/// Acts at once (it changes the tools' files, not the app's settings), so Cancel does not undo it.
public sealed partial class McpIntegrationViewModel : ObservableObject
{
    /// The Store build lives in a folder that changes with every version: AI tools get its
    /// execution alias instead, which stays put.
    public static string DefaultServerExe => Native.AppPackage.IsPackaged
        ? Native.AppPackage.AliasPath(Native.AppPackage.McpAlias)
        : Path.Combine(AppContext.BaseDirectory, Witnix.Contracts.Ipc.Executable("Witnix.Mcp"));

    public string ServerExe { get; }
    public bool Available { get; }
    public IReadOnlyList<McpClientViewModel> Clients { get; }
    public string GenericConfig => McpClient.GenericConfig(ServerExe);

    [ObservableProperty] public partial string Message { get; set; } = "";

    /// The Message says what went wrong.
    [ObservableProperty] public partial bool Failed { get; set; }

    /// The configuration was just copied: said beside its button for a moment.
    [ObservableProperty] public partial bool Copied { get; set; }

    public McpIntegrationViewModel(IReadOnlyList<McpClient> clients, string serverExe)
    {
        ServerExe = serverExe;
        Available = File.Exists(serverExe);
        Clients = clients.Select(c => new McpClientViewModel(c, this)).ToList();
    }

    public static McpIntegrationViewModel ForCurrentUser() => new(McpClient.ForCurrentUser(Native.AppPackage.PrivateAppData), DefaultServerExe);
}

public sealed partial class McpClientViewModel : ObservableObject
{
    readonly McpClient client;
    readonly McpIntegrationViewModel owner;

    public string Name => client.Name;

    [ObservableProperty] public partial McpClientStatus Status { get; private set; }

    public string StatusText => Tr.Get(Status switch
    {
        McpClientStatus.Installed => "mcp.status.installed",
        McpClientStatus.Outdated => "mcp.status.outdated",
        McpClientStatus.Available => "mcp.status.available",
        _ => "mcp.status.not_found",
    });

    public string ActionText => Tr.Get(Status switch
    {
        McpClientStatus.Installed => "mcp.remove",
        McpClientStatus.Outdated => "mcp.update",
        _ => "mcp.install",
    });

    public bool CanAct => owner.Available && Status != McpClientStatus.NotFound;
    public bool IsInstalled => Status == McpClientStatus.Installed;
    public bool IsOutdated => Status == McpClientStatus.Outdated;

    internal McpClientViewModel(McpClient client, McpIntegrationViewModel owner)
    {
        this.client = client;
        this.owner = owner;
        Refresh();
    }

    void Refresh()
    {
        try
        {
            Status = client.Status(owner.ServerExe);
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            Status = McpClientStatus.Available; // unreadable file: installing reports the reason
        }
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(ActionText));
        OnPropertyChanged(nameof(CanAct));
        OnPropertyChanged(nameof(IsInstalled));
        OnPropertyChanged(nameof(IsOutdated));
    }

    [RelayCommand]
    void Act()
    {
        owner.Failed = false;
        try
        {
            if (Status == McpClientStatus.Installed)
            {
                client.Uninstall();
                owner.Message = Tr.Format("mcp.removed", Name);
            }
            else
            {
                client.Install(owner.ServerExe);
                owner.Message = Tr.Format("mcp.done", Name);
            }
        }
        catch (McpConfigMissingException)
        {
            owner.Failed = true;
            owner.Message = Tr.Get("mcp.create_first." + client.Id);
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            owner.Failed = true;
            owner.Message = Tr.Format("mcp.failed", Name, e.Message);
        }
        Refresh();
    }
}
