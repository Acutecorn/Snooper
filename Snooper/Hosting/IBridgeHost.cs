using CUE4Parse_Conversion;
using CUE4Parse_Conversion.Options;
using CUE4Parse.UE4.Assets.Exports.Animation;
using CUE4Parse.UE4.Objects.Core.Misc;
using Serilog;
using System.Threading;
using System.Threading.Tasks;

namespace Snooper.Hosting;

public sealed record AnimationAssetReference(string Path, string Name);

public sealed record AnimationSearchProgress(int FilesScanned, int TotalFiles, int CandidateAnimations, int CompatibleAnimations);

public interface IBridgeHost
{
    public string Name { get; }
    public string ImGuiIniPath { get; }

    public bool CanBrowseAssets => false;

    public Task<IReadOnlyList<AnimationAssetReference>> FindCompatibleAnimationsAsync(FGuid skeletonGuid, IProgress<AnimationSearchProgress>? progress = null, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<AnimationAssetReference>>([]);

    public UAnimationAsset LoadAnimation(AnimationAssetReference animation)
        => throw new NotSupportedException($"{Name} cannot load animations from the asset browser.");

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
