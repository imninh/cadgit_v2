using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using CadGit.Core;
using CadGit.Core.Repo;
using CadGit.Core.Sync;
using Newtonsoft.Json.Linq;

namespace CadGit.AutoCAD.Mapping.Presentation
{
    /// <summary>Phần của một dòng chỉ có sau khi đọc blob.</summary>
    public sealed class ConflictDetail
    {
        public IReadOnlyList<string> Layers { get; }

        /// <summary>Null khi không đọc được blob.</summary>
        public ConflictComparison? Comparison { get; }

        public string? Error { get; }

        public ConflictDetail(IReadOnlyList<string> layers, ConflictComparison? comparison, string? error)
        {
            Layers = layers;
            Comparison = comparison;
            Error = error;
        }

        public void ApplyTo(ConflictRow row)
        {
            row.Layers = Layers;
            row.Comparison = Comparison;
            if (Comparison != null)
            {
                row.EntityText = ConflictModel.EntityText(row.Key, Comparison.TypeText);
                row.Detail = Comparison.Detail;
            }
            else
            {
                row.Detail = "không đọc được: " + Error;
            }
        }
    }

    /// <summary>
    /// Dữ liệu của bảng xung đột đọc từ kho. `BuildRows` không đọc blob nào nên bảng mở ngay;
    /// `ReadDetail` đọc blob của một dòng và gọi được từ nhiều luồng cùng lúc.
    /// </summary>
    public sealed class ConflictSource
    {
        private sealed class States
        {
            public string Kind = string.Empty;
            public object? Base;
            public object? Ours;
            public object? Theirs;
        }

        private readonly LocalRepo _repo;
        private readonly MergeSession _session;
        private readonly Dictionary<string, States> _pending = new Dictionary<string, States>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _resolvedKinds = new Dictionary<string, string>(StringComparer.Ordinal);

        // Mục đã giải không còn nằm trong conflicts.json: ba bản của nó lấy từ snapshot, chỉ khi có mục như vậy.
        private readonly Lazy<Snapshot?> _baseSnapshot;
        private readonly Lazy<Snapshot?> _oursSnapshot;
        private readonly Lazy<Snapshot?> _theirsSnapshot;

        private readonly Lazy<IReadOnlyList<Dictionary<string, string>>> _layerTrees;
        private readonly ConcurrentDictionary<string, string> _layerNames = new ConcurrentDictionary<string, string>(StringComparer.Ordinal);

        public ConflictSource(LocalRepo repo, MergeSession session)
        {
            _repo = repo;
            _session = session;
            foreach (var conflict in session.Conflicts)
                _pending[MergeSession.KeyOf(conflict)] = new States { Kind = conflict.Kind, Base = conflict.Base, Ours = conflict.Ours, Theirs = conflict.Theirs };
            foreach (var done in session.Resolutions) _resolvedKinds[done.Key] = done.Kind;
            _baseSnapshot = new Lazy<Snapshot?>(() => LoadSnapshot(session.Base));
            _oursSnapshot = new Lazy<Snapshot?>(() => LoadSnapshot(session.Head));
            _theirsSnapshot = new Lazy<Snapshot?>(() => LoadSnapshot(session.Theirs));
            _layerTrees = new Lazy<IReadOnlyList<Dictionary<string, string>>>(ReadLayerTrees);
        }

        public List<ConflictRow> BuildRows()
        {
            var rows = new List<ConflictRow>();
            foreach (var conflict in _session.Conflicts)
            {
                var layers = conflict.Layer != null
                    ? new[] { LayerName(conflict.Layer, conflict.Ours, conflict.Theirs) }
                    : LayersOf(conflict.Base as ObjectState, conflict.Ours as ObjectState, conflict.Theirs as ObjectState);
                string? ours = (conflict.Ours as ObjectState)?.Layer;
                string? theirs = (conflict.Theirs as ObjectState)?.Layer;
                rows.Add(new ConflictRow(
                    MergeSession.KeyOf(conflict),
                    ConflictModel.KindText(conflict.Kind),
                    ConflictModel.Describe(conflict.Oid, conflict.Layer == null ? null : layers[0], conflict.Kind,
                        ours == null ? null : LayerName(ours), theirs == null ? null : LayerName(theirs)),
                    ConflictModel.ValidChoices(conflict.Kind),
                    null,
                    layers));
            }
            foreach (var done in _session.Resolutions)
            {
                if (_pending.ContainsKey(done.Key)) continue;
                string? layer = LayerKeyOf(done.Key);
                rows.Add(new ConflictRow(
                    done.Key,
                    ConflictModel.KindText(done.Kind),
                    ConflictModel.Describe(layer == null ? done.Key : null, layer, done.Kind),
                    ConflictModel.ValidChoices(done.Kind),
                    done.Choice));
            }
            return rows;
        }

        /// <summary>Đọc ba bản của một dòng; lỗi đọc thành chữ trong kết quả, không ném ra.</summary>
        public ConflictDetail ReadDetail(ConflictRow row)
        {
            try
            {
                var states = StatesOf(row.Key);
                string? layerKey = LayerKeyOf(row.Key);
                if (layerKey != null)
                {
                    return new ConflictDetail(new[] { LayerName(layerKey, states.Ours, states.Theirs) },
                        ConflictComparison.OfLayer(states.Base as LayerInfo, states.Ours as LayerInfo, states.Theirs as LayerInfo), null);
                }
                var @base = states.Base as ObjectState;
                var ours = states.Ours as ObjectState;
                var theirs = states.Theirs as ObjectState;
                return new ConflictDetail(LayersOf(@base, ours, theirs),
                    ConflictComparison.OfObject(states.Kind, Version(@base), Version(ours), Version(theirs)), null);
            }
            catch (Exception ex)
            {
                return new ConflictDetail(row.Layers, null, ex.Message);
            }
        }

        /// <summary>Bản gốc và bản của họ để vẽ bóng; null khi bên đó không có object.</summary>
        public (JObject? Base, JObject? Theirs) Ghosts(string key)
        {
            if (LayerKeyOf(key) != null) return (null, null);
            var states = StatesOf(key);
            return (Entity(states.Base as ObjectState), Entity(states.Theirs as ObjectState));
        }

        private States StatesOf(string key)
        {
            if (_pending.TryGetValue(key, out States? known) && known != null) return known;
            string? layer = LayerKeyOf(key);
            return new States
            {
                Kind = _resolvedKinds.TryGetValue(key, out string? kind) && kind != null ? kind : string.Empty,
                Base = StateIn(_baseSnapshot.Value, key, layer),
                Ours = StateIn(_oursSnapshot.Value, key, layer),
                Theirs = StateIn(_theirsSnapshot.Value, key, layer),
            };
        }

        private static object? StateIn(Snapshot? snapshot, string key, string? layer)
        {
            if (snapshot == null) return null;
            if (layer != null) return snapshot.Layers.TryGetValue(layer, out LayerInfo? info) ? info : null;
            return snapshot.Objects.TryGetValue(key, out SnapshotObject? found) && found != null
                ? new ObjectState(found.Layer, found.Blob)
                : null;
        }

        /// <summary>Null khi `hash` không phải commit: hai nhánh không có gốc chung thì gốc là cây rỗng.</summary>
        private Snapshot? LoadSnapshot(string hash) =>
            _repo.Objects.Get(hash).Kind == ObjectKind.Commit ? _repo.LoadSnapshot(hash) : null;

        private JObject? Entity(ObjectState? state) =>
            state == null ? null : EntityConverter.FromBlob(_repo.Objects.Get(state.Blob).Body);

        private ObjectVersion? Version(ObjectState? state) =>
            state == null ? null : new ObjectVersion(Entity(state)!, state.Layer, LayerName(state.Layer));

        private static string? LayerKeyOf(string key) =>
            key.StartsWith("layer:", StringComparison.Ordinal) ? key.Substring(6) : null;

        // ---------------------------------------------------------------- tên layer

        private string[] LayersOf(ObjectState? @base, ObjectState? ours, ObjectState? theirs)
        {
            var names = new List<string>();
            foreach (var state in ours == null && theirs == null ? new[] { @base } : new[] { ours, theirs })
            {
                if (state == null) continue;
                string name = LayerName(state.Layer);
                if (!names.Contains(name)) names.Add(name);
            }
            return names.ToArray();
        }

        private string LayerName(string key, object? ours, object? theirs) =>
            (ours as LayerInfo ?? theirs as LayerInfo)?.Name ?? LayerName(key);

        private string LayerName(string key) => _layerNames.GetOrAdd(key, k =>
        {
            foreach (var tree in _layerTrees.Value)
            {
                if (tree.TryGetValue(k, out string? hash) && hash != null) return TreeReader.ReadLayer(hash, _repo.Objects.Get).Name;
            }
            return k;
        });

        /// <summary>Chỉ đọc nút gốc của cây hai bên: đủ để tra tên layer mà không dựng cả snapshot.</summary>
        private IReadOnlyList<Dictionary<string, string>> ReadLayerTrees()
        {
            var trees = new List<Dictionary<string, string>>();
            foreach (string commit in new[] { _session.Head, _session.Theirs })
            {
                var layers = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var entry in TreeReader.ReadRoot(_repo.ReadCommit(commit).Tree, _repo.Objects.Get).Layers)
                    layers[entry.Key] = entry.Value;
                trees.Add(layers);
            }
            return trees;
        }
    }
}
