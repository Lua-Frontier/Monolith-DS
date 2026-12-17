using System.Numerics;
using Robust.Shared.Map;

namespace Content.Client._LuaM.Parallax;

// LuaM-start
/// <summary>Смещение дальнего фона после переноса грида под камерой.</summary>
public struct GridParallaxTransition
{
    private const float JumpDistance = 4f;
    private const float Duration = 0.25f;

    private EntityUid _target;
    private MapId _map;
    private EntityUid? _grid;
    private Matrix3x2 _previous;
    private Vector2 _start;
    private float _elapsed;

    public Vector2 Offset { get; private set; }

    public void Update(EntityUid target, MapId map, EntityUid? grid, Matrix3x2 gridToWorld,
        Vector2 localEye, float frameTime, float travel = 0f)
    {
        if (_target != target || _map != map)
            this = default;

        // Сравниваем одну точку палубы в двух кадрах. Ходьба, езда и переход
        // через стык сами по себе не должны сдвигать небо.
        var jump = grid != null && grid == _grid
            ? Vector2.Transform(localEye, gridToWorld) - Vector2.Transform(localEye, _previous)
            : Vector2.Zero;
        _target = target;
        _map = map;
        _grid = grid;
        _previous = gridToWorld;

        var threshold = JumpDistance + travel;
        if (jump.LengthSquared() >= threshold * threshold)
        {
            // Обратный скачок на следующем кадре сразу компенсирует первый.
            Offset += jump;
            _start = Offset;
            _elapsed = 0f;
        }
        else if (Offset != Vector2.Zero)
        {
            _elapsed += frameTime;
            var t = Math.Clamp(_elapsed / Duration, 0f, 1f);
            Offset = _start * (1f - t * t * (3f - 2f * t));
        }
    }
}
// LuaM-end
