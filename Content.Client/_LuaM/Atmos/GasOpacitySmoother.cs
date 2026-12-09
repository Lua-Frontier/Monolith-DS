namespace Content.Client._LuaM.Atmos;

// -- Плавное заполнение тайла газом. Сервер присылает прозрачность газа на тайле скачками, раз в обновление атмоса;
// -- клиент доводит показанное значение до присланного за доли секунды. Тайл, из которого газ ушёл, гаснет так же плавно
public sealed class GasOpacitySmoother
{
    // -- Постоянная времени: за неё показанная прозрачность проходит ~63% пути к присланной
    private const float TimeConstant = 0.12f;
    private const float VisibleOpacity = 0.5f;
    private const int PruneFrames = 600;

    private readonly Dictionary<EntityUid, GridCache> _grids = new();
    private readonly List<EntityUid> _staleGrids = new();
    private int _frame;
    private float _step;

    public void Step(float frameTime)
    {
        _frame++;
        _step = frameTime <= 0f ? 0f : 1f - MathF.Exp(-frameTime / TimeConstant);
        if (_frame % PruneFrames != 0)
            return;

        _staleGrids.Clear();
        foreach (var (uid, cache) in _grids)
        {
            if (_frame - cache.Frame > PruneFrames)
                _staleGrids.Add(uid);
        }

        foreach (var uid in _staleGrids)
            _grids.Remove(uid);
    }

    // -- Первый вызов за кадр для грида двигает значения, повторные (другие вьюпорты) только читают
    public GridCache Begin(EntityUid grid)
    {
        if (!_grids.TryGetValue(grid, out var cache))
        {
            cache = new GridCache();
            _grids[grid] = cache;
        }

        cache.Updating = cache.Frame != _frame;
        cache.Frame = _frame;
        cache.Step = _step;
        return cache;
    }

    public sealed class GridCache
    {
        private readonly Dictionary<Vector2i, Tile> _tiles = new();
        internal int Frame = -1;
        internal bool Updating;
        internal float Step;

        public float[] Smooth(Vector2i tile, byte[] target)
        {
            if (!_tiles.TryGetValue(tile, out var entry) || entry.Values.Length != target.Length)
            {
                entry = new Tile(new float[target.Length]);
                _tiles[tile] = entry;
            }

            entry.Frame = Frame;
            if (!Updating)
                return entry.Values;

            var values = entry.Values;
            for (var i = 0; i < values.Length; i++)
            {
                values[i] += (target[i] - values[i]) * Step;
            }

            return values;
        }

        // -- Тайлы, где газа уже нет: гасим к нулю и отдаём на отрисовку, погасшие забываем
        public void Fading(List<(Vector2i Tile, float[] Values)> into)
        {
            into.Clear();
            foreach (var (tile, entry) in _tiles)
            {
                if (entry.Frame == Frame)
                    continue;

                var values = entry.Values;
                var visible = false;
                for (var i = 0; i < values.Length; i++)
                {
                    if (Updating)
                        values[i] -= values[i] * Step;

                    visible |= values[i] > VisibleOpacity;
                }

                if (visible)
                    into.Add((tile, values));
                else
                    _tiles.Remove(tile);
            }
        }

        private sealed class Tile(float[] values)
        {
            public readonly float[] Values = values;
            public int Frame;
        }
    }
}
