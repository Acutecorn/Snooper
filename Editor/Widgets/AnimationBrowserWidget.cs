using System.Numerics;
using Editor.Managers;
using ImGuiNET;
using Snooper;
using Snooper.Hosting;
using Snooper.Rendering.Components.Mesh;
using Snooper.UI;

namespace Editor.Widgets;

public sealed class AnimationBrowserWidget : PanelWidget
{
    private enum ListMode { All, Favorites, Recent }
    private enum SortMode { Name, Folder, Path }

    public override string PanelTitle => "Animations";
    public override PanelGroup Group => PanelGroup.Editor;

    private readonly HashSet<string> _favorites = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _recent = [];
    private readonly List<int> _rows = [];
    private readonly List<string> _folders = [];
    private string _search = "";
    private string _folderFilter = "All folders";
    private SortMode _sortMode;
    private bool _shuffle;
    private bool _autoAdvance;
    private int _lastAutoAdvancedIndex = -1;
    private string _lastSearch = "";
    private int _lastComponentId = -1;
    private int _lastAnimationCount = -1;
    private string? _lastPlayedKey;
    private ListMode _mode;
    private bool _rowsDirty = true;

    protected override void DrawContents(EditorManager editor)
    {
        var mesh = editor.SelectedComponent as SkeletalMeshComponent
                   ?? editor.SelectedActor?.RootComponent as SkeletalMeshComponent;
        if (mesh == null)
        {
            ImGui.TextDisabled("Select a skeletal mesh to browse compatible animations.");
            return;
        }

        mesh.UpdateAnimationSearch();
        if (_lastComponentId != mesh.Id || _lastAnimationCount != mesh.CompatibleAnimations.Count)
        {
            _lastComponentId = mesh.Id;
            _lastAnimationCount = mesh.CompatibleAnimations.Count;
            RebuildFolderChoices(mesh);
            _rowsDirty = true;
        }

        if (mesh.Animation is { } currentAnimation)
        {
            var key = $"{currentAnimation.Path}|{currentAnimation.Name}";
            if (_lastPlayedKey != key)
            {
                _lastPlayedKey = key;
                AddRecent(new AnimationAssetReference(currentAnimation.Path, currentAnimation.Name));
            }
        }
        else _lastPlayedKey = null;

        DrawHeader(editor, mesh);
        if (mesh.IsSearchingAnimations)
        {
            var progress = mesh.AnimationSearchProgress;
            var fraction = progress is { TotalFiles: > 0 } p ? (float)p.FilesScanned / p.TotalFiles : 0f;
            ImGui.ProgressBar(fraction, new Vector2(-1, 0), progress is { } value
                ? $"{value.FilesScanned:N0}/{value.TotalFiles:N0} packages · {value.CompatibleAnimations:N0} matches"
                : "Searching game assets…");
            return;
        }

        if (mesh.AnimationSearchError is { } error)
        {
            ImGui.TextWrapped($"Could not find animations: {error}");
            return;
        }

        if (!mesh.AnimationSearchCompleted)
        {
            ImGui.TextDisabled("Find compatible animations for this skeleton.");
            return;
        }

        if (mesh.CompatibleAnimations.Count == 0)
        {
            ImGui.TextDisabled("No compatible animations were found for this skeleton.");
            return;
        }

        DrawFilters(mesh);
        AdvanceWhenFinished(mesh);
        DrawPlaybackControls(mesh);
        DrawAnimationList(mesh);
    }

    private void DrawHeader(EditorManager editor, SkeletalMeshComponent mesh)
    {
        ImGui.TextUnformatted(mesh.Descriptor.Skeleton?.Name ?? mesh.Name);
        ImGui.SameLine();
        ImGui.TextDisabled($"{mesh.CompatibleAnimations.Count:N0} compatible animations");

        ImGui.SameLine();
        var showSkeleton = editor.ShowSkeletonOverlay;
        if (ImGui.Checkbox("Show Skeleton", ref showSkeleton)) editor.ShowSkeletonOverlay = showSkeleton;

        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X - 132f);
        if (ImGui.InputTextWithHint("##AnimationFilter", $"{Settings.MagnifyingGlassIcon}  Filter by name or path", ref _search, 256,
                ImGuiInputTextFlags.AutoSelectAll | ImGuiInputTextFlags.EscapeClearsAll))
        {
            _lastSearch = _search;
            _rowsDirty = true;
        }
        ImGui.SameLine();
        ImGui.BeginDisabled(mesh.IsSearchingAnimations);
        if (ImGui.Button(mesh.AnimationSearchCompleted ? "Rescan" : "Find"))
        {
            mesh.FindCompatibleAnimations();
            _rowsDirty = true;
        }
        ImGui.EndDisabled();

        if (mesh.AnimationSearchProgress is { } progress && mesh.AnimationSearchCompleted)
        {
            ImGui.TextDisabled($"Scanned {progress.FilesScanned:N0} packages · checked {progress.CandidateAnimations:N0} animation assets");
        }
    }

    private void DrawFilters(SkeletalMeshComponent mesh)
    {
        if (ModeButton("All", ListMode.All)) { _mode = ListMode.All; _rowsDirty = true; }
        ImGui.SameLine();
        if (ModeButton($"Favorites ({_favorites.Count:N0})", ListMode.Favorites)) { _mode = ListMode.Favorites; _rowsDirty = true; }
        ImGui.SameLine();
        if (ModeButton($"Recent ({_recent.Count:N0})", ListMode.Recent)) { _mode = ListMode.Recent; _rowsDirty = true; }

        if (_lastSearch != _search)
        {
            _lastSearch = _search;
            _rowsDirty = true;
        }

        ImGui.SetNextItemWidth(MathF.Max(110f, ImGui.GetContentRegionAvail().X * 0.48f));
        if (ImGui.BeginCombo("##AnimationFolder", _folderFilter))
        {
            if (ImGui.Selectable("All folders", _folderFilter == "All folders"))
            {
                _folderFilter = "All folders";
                _rowsDirty = true;
            }
            foreach (var folder in _folders)
            {
                if (!ImGui.Selectable(folder, _folderFilter == folder)) continue;
                _folderFilter = folder;
                _rowsDirty = true;
            }
            ImGui.EndCombo();
        }

        ImGui.SameLine();
        ImGui.SetNextItemWidth(MathF.Max(105f, ImGui.GetContentRegionAvail().X * 0.45f));
        var sortLabel = _sortMode switch
        {
            SortMode.Folder => "Folder",
            SortMode.Path => "Path",
            _ => "Name A-Z"
        };
        if (ImGui.BeginCombo("##AnimationSort", sortLabel))
        {
            if (ImGui.Selectable("Name A-Z", _sortMode == SortMode.Name)) { _sortMode = SortMode.Name; _rowsDirty = true; }
            if (ImGui.Selectable("Folder", _sortMode == SortMode.Folder)) { _sortMode = SortMode.Folder; _rowsDirty = true; }
            if (ImGui.Selectable("Path", _sortMode == SortMode.Path)) { _sortMode = SortMode.Path; _rowsDirty = true; }
            ImGui.EndCombo();
        }

        if (_rowsDirty) RebuildRows(mesh);
        ImGui.SameLine();
        var filteredIndex = _rows.IndexOf(mesh.SelectedAnimationIndex);
        ImGui.TextDisabled(filteredIndex >= 0 ? $"{filteredIndex + 1:N0} / {_rows.Count:N0}" : $"- / {_rows.Count:N0}");

        bool ModeButton(string label, ListMode mode)
        {
            if (_mode == mode) ImGui.PushStyleColor(ImGuiCol.Button, ImGui.GetColorU32(ImGuiCol.ButtonActive));
            var clicked = ImGui.Button(label);
            if (_mode == mode) ImGui.PopStyleColor();
            return clicked;
        }
    }

    private void RebuildRows(SkeletalMeshComponent mesh)
    {
        _rows.Clear();
        var query = _search.Trim();
        var animations = mesh.CompatibleAnimations;

        IEnumerable<int> candidates = _mode switch
        {
            ListMode.Favorites => Enumerable.Range(0, animations.Count).Where(i => _favorites.Contains(Key(animations[i]))),
            ListMode.Recent => _recent.Select(key => FindByKey(animations, key)).Where(i => i >= 0),
            _ => Enumerable.Range(0, animations.Count)
        };

        foreach (var i in candidates)
        {
            var animation = animations[i];
            if (_folderFilter != "All folders" && !FolderGroup(animation.Path).Equals(_folderFilter, StringComparison.OrdinalIgnoreCase)) continue;
            if (query.Length > 0
                && !animation.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                && !animation.Path.Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
            _rows.Add(i);
        }

        if (!(_mode == ListMode.Recent && _sortMode == SortMode.Name))
        {
            if (_sortMode == SortMode.Name)
                _rows.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(animations[a].Name, animations[b].Name));
            else if (_sortMode == SortMode.Folder)
                _rows.Sort((a, b) =>
                {
                    var folder = StringComparer.OrdinalIgnoreCase.Compare(FolderGroup(animations[a].Path), FolderGroup(animations[b].Path));
                    return folder != 0 ? folder : StringComparer.OrdinalIgnoreCase.Compare(animations[a].Name, animations[b].Name);
                });
            else
                _rows.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(animations[a].Path, animations[b].Path));
        }

        _rowsDirty = false;

        static int FindByKey(IReadOnlyList<AnimationAssetReference> list, string key)
        {
            for (var i = 0; i < list.Count; i++)
                if (Key(list[i]) == key) return i;
            return -1;
        }
    }

    private void DrawPlaybackControls(SkeletalMeshComponent mesh)
    {
        ImGui.SeparatorText("Playback");
        var buttonHeight = ImGui.GetFrameHeight() * 1.2f;
        var transportWidth = MathF.Max(74f, (ImGui.GetContentRegionAvail().X - 84f) / 3f);

        ImGui.BeginDisabled(_rows.Count == 0);
        if (ImGui.Button($"{Settings.AngleLeftIcon}  Previous", new Vector2(transportWidth, buttonHeight)))
            MoveSelection(mesh, -1);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Previous animation  (←)");
        ImGui.SameLine();

        var playing = mesh.Playback is { IsPlaying: true };
        if (ImGui.Button(playing ? "Pause" : $"{Settings.PlayIcon}  Play", new Vector2(transportWidth, buttonHeight)))
        {
            if (mesh.Playback is { } playback) playback.IsPlaying = !playback.IsPlaying;
            else if (mesh.SelectedAnimationIndex >= 0) mesh.SelectCompatibleAnimation(mesh.SelectedAnimationIndex);
            else if (_rows.Count > 0) mesh.SelectCompatibleAnimation(_rows[0]);
        }
        ImGui.SameLine();

        if (ImGui.Button($"{Settings.AngleRightIcon}  Next", new Vector2(transportWidth, buttonHeight)))
            MoveNext(mesh);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Next animation");
        ImGui.EndDisabled();

        ImGui.SameLine();
        ImGui.Checkbox("Shuffle", ref _shuffle);
        if (mesh.Playback is { } current)
        {
            if (ImGui.Checkbox("Loop", ref current.IsLooping)) _lastAutoAdvancedIndex = -1;
            ImGui.SameLine();
            ImGui.Checkbox("Auto-next", ref _autoAdvance);

            ImGui.TextUnformatted(mesh.Animation?.Name ?? "Select an animation");
            ImGui.SameLine();
            ImGui.TextDisabled($"({current.Duration:0.00}s)");
            ImGui.SameLine();
            ImGui.SetNextItemWidth(MathF.Min(82f, ImGui.GetContentRegionAvail().X));
            ImGui.DragFloat("##AnimationSpeed", ref current.PlayRate, 0.01f, 0.1f, 5f, "%.2fx", ImGuiSliderFlags.AlwaysClamp);

            var time = current.Time;
            if (ImGui.SliderFloat("##AnimationTime", ref time, 0f, MathF.Max(current.Duration, 0.01f), "%.2fs"))
                current.Seek(time);
        }
        else
        {
            ImGui.TextDisabled("Choose a result or use Next to preview an animation.");
        }
    }

    private void MoveNext(SkeletalMeshComponent mesh)
    {
        if (_shuffle && _rows.Count > 1)
        {
            var current = _rows.IndexOf(mesh.SelectedAnimationIndex);
            var choice = Random.Shared.Next(_rows.Count - 1);
            if (current >= 0 && choice >= current) choice++;
            mesh.SelectCompatibleAnimation(_rows[choice]);
            AddRecent(mesh.CompatibleAnimations[_rows[choice]]);
            return;
        }

        MoveSelection(mesh, 1);
    }

    private void AdvanceWhenFinished(SkeletalMeshComponent mesh)
    {
        if (!_autoAdvance || mesh.Playback is not { IsPlaying: true, IsLooping: false } playback || playback.Duration <= 0f)
        {
            _lastAutoAdvancedIndex = -1;
            return;
        }

        if (playback.Time < playback.Duration)
        {
            _lastAutoAdvancedIndex = -1;
            return;
        }

        if (_lastAutoAdvancedIndex == mesh.SelectedAnimationIndex) return;
        _lastAutoAdvancedIndex = mesh.SelectedAnimationIndex;
        if (_rows.Count > 1) MoveNext(mesh);
        else playback.Seek(0f);
    }

    private void MoveSelection(SkeletalMeshComponent mesh, int delta)
    {
        if (_rows.Count == 0) return;

        var current = _rows.IndexOf(mesh.SelectedAnimationIndex);
        var next = current < 0
            ? (delta > 0 ? 0 : _rows.Count - 1)
            : (current + delta + _rows.Count) % _rows.Count;
        var index = _rows[next];
        mesh.SelectCompatibleAnimation(index);
        AddRecent(mesh.CompatibleAnimations[index]);
    }

    private void DrawAnimationList(SkeletalMeshComponent mesh)
    {
        var height = ImGui.GetTextLineHeightWithSpacing();
        if (ImGui.BeginChild("##AnimationRows", Vector2.Zero, ImGuiChildFlags.FrameStyle))
        {
            unsafe
            {
                var clipper = new ImGuiListClipperPtr(ImGuiNative.ImGuiListClipper_ImGuiListClipper());
                clipper.Begin(_rows.Count, height);
                while (clipper.Step())
                {
                    for (var row = clipper.DisplayStart; row < clipper.DisplayEnd; row++)
                    {
                        var index = _rows[row];
                        var animation = mesh.CompatibleAnimations[index];
                        var selected = index == mesh.SelectedAnimationIndex;
                        ImGui.PushID(index);
                        if (ImGui.Selectable($"{animation.Name}##animation", selected))
                        {
                            mesh.SelectCompatibleAnimation(index);
                            AddRecent(animation);
                        }
                        if (ImGui.IsItemHovered()) ImGui.SetTooltip(animation.Path);

                        ImGui.SameLine(ImGui.GetWindowWidth() - ImGui.GetFrameHeight() * 1.7f);
                        var favorite = _favorites.Contains(Key(animation));
                        if (ImGui.SmallButton(favorite ? "\uf005" : "\uf006"))
                        {
                            if (!(_favorites.Remove(Key(animation)))) _favorites.Add(Key(animation));
                            _rowsDirty = true;
                        }
                        ImGui.PopID();
                    }
                }
                clipper.End();
                clipper.Destroy();
            }
        }
        ImGui.EndChild();
    }

    private void RebuildFolderChoices(SkeletalMeshComponent mesh)
    {
        _folders.Clear();
        _folders.AddRange(mesh.CompatibleAnimations
            .Select(animation => FolderGroup(animation.Path))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(folder => folder, StringComparer.OrdinalIgnoreCase));
        if (_folderFilter != "All folders" && !_folders.Contains(_folderFilter, StringComparer.OrdinalIgnoreCase))
            _folderFilter = "All folders";
    }

    private static string FolderGroup(string path)
    {
        var normalized = path.Replace('\\', '/');
        var gameIndex = normalized.IndexOf("/Game/", StringComparison.OrdinalIgnoreCase);
        var relative = gameIndex >= 0 ? normalized[(gameIndex + 6)..] : normalized.Trim('/');
        var slash = relative.IndexOf('/');
        var folder = slash >= 0 ? relative[..slash] : relative;
        return string.IsNullOrWhiteSpace(folder) ? "(root)" : folder;
    }

    private void AddRecent(AnimationAssetReference animation)
    {
        var key = Key(animation);
        _recent.Remove(key);
        _recent.Insert(0, key);
        if (_recent.Count > 30) _recent.RemoveAt(_recent.Count - 1);
        _rowsDirty = true;
    }

    private static string Key(AnimationAssetReference animation) => $"{animation.Path}|{animation.Name}";
}
