using CUE4Parse_Conversion;
using CUE4Parse_Conversion.Options;
using CUE4Parse.UE4.Assets.Exports.Animation;
using CUE4Parse.UE4.Objects.Core.Misc;
using Serilog;
using System.Threading;
using System.Threading.Tasks;

namespace Snooper.Hosting;

public interface IBridgeHost
{
    public string Name { get; }
    public string ImGuiIniPath { get; }

    public bool CanBrowseAssets => false;

    public Task<IReadOnlyList<UAnimationAsset>> FindCompatibleAnimationsAsync(FGuid skeletonGuid, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<UAnimationAsset>>([]);

#if DEBUG
    public bool SuppressViewerLogs { get; set; }
#endif

    public ExportSession Session { get; }
    public void ShowExportSession();
}

internal sealed class StandaloneHost : IBridgeHost
{
    public string Name => "Snooper";
    public string ImGuiIniPath => "./snooper.ini";

#if DEBUG
    public bool SuppressViewerLogs { get; set; }
#endif

    public ExportSession Session { get; } = new();
    public void ShowExportSession() => throw new NotImplementedException();
}

