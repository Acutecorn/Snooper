using System.Numerics;
using CUE4Parse_Conversion;
using CUE4Parse.UE4.Assets.Exports.Animation;
using CUE4Parse.UE4.Assets.Exports.Component.SkeletalMesh;
using CUE4Parse.UE4.Assets.Exports.Engine;
using CUE4Parse.UE4.Assets.Exports.SkeletalMesh;
using ImGuiNET;
using Serilog;
using Snooper.Core;
using Snooper.Extensions;
using Snooper.Hosting;
using Snooper.Rendering.Components.Descriptors.Animations;
using Snooper.Rendering.Components.Transforms;
using Snooper.Rendering.Systems;
using Snooper.UI;
using System.Threading.Tasks;

namespace Snooper.Rendering.Components.Mesh;

[DefaultActorSystem(typeof(AnimationClockSystem))]
public class SkeletalMeshComponent : SkinnedMeshComponent
{
    protected override DirtyFlags SupportedDirtyFlags => base.SupportedDirtyFlags | DirtyFlags.Animation;

    private Task<IReadOnlyList<AnimationAssetReference>>? _animationSearch;
    private IReadOnlyList<AnimationAssetReference> _compatibleAnimations = [];
    private AnimationSearchProgress? _animationSearchProgress;
    private int _selectedAnimationIndex = -1;
    private string? _animationSearchError;
    private bool _animationSearchCompleted;

    public AnimationPlayback? Playback { get; private set; }
    public SequenceBaseDescriptor? Animation => Playback?.Animation;

    private SkeletalMeshComponent(SkeletalMeshComponent other) : base(other)
    {
        Playback = other.Playback;
    }

    public SkeletalMeshComponent(USkinnedAsset skinnedAsset, Transform? transform = null) : base(skinnedAsset, transform)
    {

    }

    public SkeletalMeshComponent(USkeletalMesh skeletalMesh, Transform? transform, UAnimationAsset? animToPlay, float playPosition = 0f) : this(skeletalMesh, transform)
    {
        SetAnimation(animToPlay, playPosition);
    }

    public SkeletalMeshComponent(UAnimationAsset animToPlay, float playPosition = 0f, float playRate = 1f) : this(animToPlay.Skeleton?.Load<USkeleton>() ?? throw new InvalidOperationException($"Failed to load skeleton for animation asset {animToPlay.Name}"))
    {
        SetAnimation(animToPlay, playPosition, playRate);
    }

    public SkeletalMeshComponent(USkeleton skeleton, Transform? transform = null) : base(skeleton, transform)
    {

    }

    public SkeletalMeshComponent(USkeletalMesh skeletalMesh, USkeletalMeshComponent component) : base(skeletalMesh, component)
    {
        if (component.AnimationData is { } animationData && animationData.AnimToPlay.TryLoad<UAnimationAsset>(out var animToPlay))
        {
            SetAnimation(animToPlay, animationData.SavedPosition, animationData.SavedPlayRate);
        }
    }

    public void SetAnimation(UAnimationAsset? animToPlay, float playPosition = 0f, float playRate = 1f)
    {
        Playback?.Despawn();
        Bind(animToPlay != null ? AnimationPlayback.Create(animToPlay, playPosition, playRate) : null);
    }

    public void Bind(AnimationPlayback? playback)
    {
        if (Playback == playback) return;

        Playback?.Detach(this);
        Playback = playback;
        Playback?.Attach(this);

        MarkDirty(DirtyFlags.Animation);
    }

    public override void Export(ExportSession session, CancellationToken ct = default)
    {
        // export the mesh then export whatever animation was set to this component, if any
        base.Export(session, ct);
        if (Actor?.ActorManager is not { } manager || Animation is null)
            return;

        try
        {
            session.Add(manager.FileProvider.LoadPackageObject(Animation.Path, Animation.Name));
        }
        catch (Exception e)
        {
            Log.Warning(e, "{Animation} could not be queued for export", Animation.Path);
        }
    }

    private const string HeaderLabel = "Animation";
    private HeaderButtons HeaderButtons => field ??= new HeaderButtons(HeaderLabel)
        .Add(() => Playback is { IsPlaying: true } ? "\uf04c" : "\uf04b", "Play/Pause", () => Playback?.IsPlaying = Playback is { IsPlaying: false })
        .Add(Settings.CopyIcon, "Copy Path", () => ImGui.SetClipboardText(Animation?.Path));

    public override void DrawControls()
    {
        base.DrawControls();

        DrawAnimationBrowser();

        if (Playback is not { } playback || Animation is not { } animation) return;

        var compatible = Animation.Skeleton.Guid == Descriptor.Skeleton?.Guid;
        if (!compatible)
        {
            ImGui.PushStyleColor(ImGuiCol.Header, new Vector4(1.0f, 0.5f, 0.0f, 0.5f));
            ImGui.PushStyleColor(ImGuiCol.HeaderHovered, new Vector4(1.0f, 0.5f, 0.2f, 0.6f));
            ImGui.PushStyleColor(ImGuiCol.HeaderActive, ImGui.GetColorU32(ImGuiCol.HeaderHovered));
        }
        var open = ImGui.CollapsingHeader(HeaderLabel, ImGuiTreeNodeFlags.DefaultOpen | ImGuiTreeNodeFlags.AllowOverlap);
        if (!compatible)
        {
            ImGui.PopStyleColor(3);
            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip("This animation's skeleton does not match the mesh's skeleton.\nAnimation playback may not work as expected.");
            }
        }
        HeaderButtons.Draw(ImGui.GetItemRectMin(), ImGui.GetItemRectSize());

        if (!open) return;

        EditorUI.PropertyValueTable(HeaderLabel, () =>
        {
            EditorUI.Text("Name", animation.Name);
            EditorUI.Text("Skeleton", animation.Skeleton.Name ?? Settings.NoName);
            EditorUI.Text("Duration", $"{animation.Duration:0.00} seconds");
            ImGui.SameLine();
            ImGui.TextDisabled($"(in {animation.Segments.Count} segment{(animation.Segments.Count != 1 ? "s" : "")})");

            if (playback.Components.Count > 1)
            {
                EditorUI.Text("Shared With", $"{playback.Components.Count - 1} other mesh{(playback.Components.Count != 2 ? "es" : "")}");
            }

            EditorUI.Property("Play Position");
            if (ImGui.DragFloat("##PlayPosition", ref playback.PlayPosition, animation.Duration / 1000f, 0f, animation.Duration, "%.2fs", ImGuiSliderFlags.AlwaysClamp))
            {
                playback.Seek(playback.PlayPosition); // the play position is where playback begins, so moving it seeks there
            }
            EditorUI.Property("Play Rate");
            ImGui.DragFloat("##PlayRate", ref playback.PlayRate, 0.01f, 0.1f, 5f, "%.2fx", ImGuiSliderFlags.AlwaysClamp);
        });
    }

    private void DrawAnimationBrowser()
    {
        if (!ImGui.CollapsingHeader("Animation Browser", ImGuiTreeNodeFlags.DefaultOpen)) return;

        if (_animationSearch is { IsCompleted: true } search)
        {
            _animationSearch = null;
            try
            {
                _compatibleAnimations = search.GetAwaiter().GetResult();
                _animationSearchCompleted = true;
                _selectedAnimationIndex = Animation is { } current
                    ? IndexOfAnimation(current)
                    : -1;
                _animationSearchError = null;
            }
            catch (Exception e)
            {
                _compatibleAnimations = [];
                _animationSearchCompleted = true;
                _selectedAnimationIndex = -1;
                _animationSearchError = e.Message;
            }
        }

        ImGui.BeginDisabled(_animationSearch is { IsCompleted: false });
        if (ImGui.Button(_animationSearchCompleted ? "Refresh animations" : "Find compatible animations"))
        {
            _animationSearchCompleted = false;
            _animationSearchError = null;
            _animationSearchProgress = new AnimationSearchProgress(0, 0, 0, 0);
            _animationSearch = Bridge.FindCompatibleAnimationsAsync(
                Pose.Skeleton.Guid,
                new Progress<AnimationSearchProgress>(progress => _animationSearchProgress = progress));
        }
        ImGui.EndDisabled();

        if (_animationSearch is { IsCompleted: false })
        {
            ImGui.SameLine();
            ImGui.TextDisabled("Searching game assets…");
            if (_animationSearchProgress is { } progress)
            {
                var fraction = progress.TotalFiles > 0 ? (float) progress.FilesScanned / progress.TotalFiles : 0f;
                ImGui.ProgressBar(fraction, new Vector2(-1, 0), $"{progress.FilesScanned:N0}/{progress.TotalFiles:N0} packages · {progress.CompatibleAnimations:N0} matches · {progress.CandidateAnimations:N0} animation assets checked");
            }
            return;
        }

        if (_animationSearchError is { } error)
        {
            ImGui.TextWrapped($"Could not find animations: {error}");
            return;
        }

        if (_animationSearchCompleted && _animationSearchProgress is { } completedProgress)
            ImGui.TextDisabled($"{_compatibleAnimations.Count:N0} compatible animations found · scanned {completedProgress.FilesScanned:N0} packages ({completedProgress.CandidateAnimations:N0} animation assets checked)");

        if (_compatibleAnimations.Count == 0)
        {
            ImGui.TextDisabled(_animationSearchCompleted
                ? "No compatible animations were found for this skeleton."
                : "Find compatible animations for this skeleton.");
            return;
        }

        if (_animationSearchProgress is null)
            ImGui.TextDisabled($"{_compatibleAnimations.Count:N0} compatible animations");
        ImGui.SameLine();
        if (ImGui.Button("Previous")) SelectAnimation(_selectedAnimationIndex <= 0 ? _compatibleAnimations.Count - 1 : _selectedAnimationIndex - 1);
        ImGui.SameLine();
        if (ImGui.Button("Next")) SelectAnimation((_selectedAnimationIndex + 1) % _compatibleAnimations.Count);

        var preview = _selectedAnimationIndex >= 0 && _selectedAnimationIndex < _compatibleAnimations.Count
            ? _compatibleAnimations[_selectedAnimationIndex].Name
            : "Choose an animation";
        if (ImGui.BeginCombo("##CompatibleAnimations", preview))
        {
            for (var i = 0; i < _compatibleAnimations.Count; i++)
            {
                var animation = _compatibleAnimations[i];
                var selected = i == _selectedAnimationIndex;
                if (ImGui.Selectable($"{animation.Name}  —  {animation.Path}", selected)) SelectAnimation(i);
                if (selected) ImGui.SetItemDefaultFocus();
            }
            ImGui.EndCombo();
        }
    }

    private int IndexOfAnimation(SequenceBaseDescriptor current)
    {
        for (var i = 0; i < _compatibleAnimations.Count; i++)
        {
            if (_compatibleAnimations[i].Name == current.Name && _compatibleAnimations[i].Path == current.Path)
                return i;
        }
        return -1;
    }

    private void SelectAnimation(int index)
    {
        if (index < 0 || index >= _compatibleAnimations.Count) return;
        _selectedAnimationIndex = index;
        SetAnimation(Bridge.LoadAnimation(_compatibleAnimations[index]));
    }

    private void DrawInfoPopup()
    {
        var viewport = ImGui.GetMainViewport();
        ImGui.SetNextWindowSize(viewport.WorkSize * 0.75f, ImGuiCond.Always);
        ImGui.SetNextWindowPos(viewport.GetCenter(), ImGuiCond.Always, new Vector2(0.5f));

        var open = true;
        var flags = ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoResize;
        if (ImGui.BeginPopupModal("##AnimationInfo", ref open, flags))
        {
            if (ImGui.BeginChild("##AnimationInfoBody", Vector2.Zero, ImGuiChildFlags.FrameStyle))
            {
                Animation?.DrawControls(Playback?.Time ?? 0f);
            }
            ImGui.EndChild();
            ImGui.EndPopup();
        }
    }

    public override object Clone() => new SkeletalMeshComponent(this);
}
