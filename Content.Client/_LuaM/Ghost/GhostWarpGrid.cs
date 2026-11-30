using System.Numerics;
using Robust.Client.UserInterface.Controls;

namespace Content.Client._LuaM.Ghost;

// -- Сетка кнопок одинаковой ширины: число колонок подстраивается под ширину окна, скрытые кнопки не занимают ячеек
public sealed class GhostWarpGrid : Container
{
    public float MinCellWidth { get; set; } = 140;
    public float Separation { get; set; } = 3;

    private int Columns(float width)
    {
        return Math.Max(1, (int) ((width + Separation) / (MinCellWidth + Separation)));
    }

    private float CellWidth(float width, int columns)
    {
        return Math.Max(0, (width - Separation * (columns - 1)) / columns);
    }

    protected override Vector2 MeasureOverride(Vector2 availableSize)
    {
        var width = float.IsFinite(availableSize.X) ? availableSize.X : MinCellWidth;
        var columns = Columns(width);
        var cell = CellWidth(width, columns);

        var rowHeight = 0f;
        var count = 0;
        foreach (var child in Children)
        {
            if (!child.Visible)
                continue;

            child.Measure(new Vector2(cell, float.PositiveInfinity));
            rowHeight = Math.Max(rowHeight, child.DesiredSize.Y);
            count++;
        }

        if (count == 0)
            return Vector2.Zero;

        // -- Ширину берём всю доступную, иначе при раскладке число колонок разойдётся с замером
        var rows = (count + columns - 1) / columns;
        return new Vector2(width, rows * rowHeight + (rows - 1) * Separation);
    }

    protected override Vector2 ArrangeOverride(Vector2 finalSize)
    {
        var columns = Columns(finalSize.X);
        var cell = CellWidth(finalSize.X, columns);

        var rowHeight = 0f;
        foreach (var child in Children)
        {
            if (child.Visible)
                rowHeight = Math.Max(rowHeight, child.DesiredSize.Y);
        }

        var index = 0;
        foreach (var child in Children)
        {
            if (!child.Visible)
                continue;

            var column = index % columns;
            var row = index / columns;
            child.Arrange(UIBox2.FromDimensions(
                column * (cell + Separation),
                row * (rowHeight + Separation),
                cell,
                rowHeight));
            index++;
        }

        return finalSize;
    }
}
