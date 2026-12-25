namespace IpadMonitor;

public readonly record struct Box(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;
}

/// <summary>Vị trí iPad cạnh các màn hình khác, tính theo điểm ảnh.</summary>
public static class Placement
{
    /// <summary>iPad nằm phía nào của khung bao các màn hình khác, lệch bao nhiêu dọc theo cạnh đó.</summary>
    public static (string Side, int Offset) SideOf(Box others, Box ipad)
    {
        if (ipad.Right <= others.X) return ("left", ipad.Y - others.Y);
        if (ipad.Bottom <= others.Y) return ("above", ipad.X - others.X);
        if (ipad.Y >= others.Bottom) return ("below", ipad.X - others.X);
        return ("right", ipad.Y - others.Y);
    }

    public static (int X, int Y) Position(Box others, int width, int height, string side, int offset)
    {
        bool beside = side is "left" or "right";
        // Các màn hình phải chạm nhau; xoay iPad có thể làm độ lệch cũ quá lớn.
        offset = Math.Min(Math.Max(offset, 1 - (beside ? height : width)),
                          (beside ? others.Height : others.Width) - 1);
        return side switch
        {
            "left" => (others.X - width, others.Y + offset),
            "above" => (others.X + offset, others.Y - height),
            "below" => (others.X + offset, others.Bottom),
            _ => (others.Right, others.Y + offset),
        };
    }

    /// <summary>
    /// Cỡ màn hình ảo khi khớp với laptop: cùng tỉ lệ với laptop, mà chữ vẫn to như ở 200%.
    /// Windows vẽ mỗi cửa sổ theo một tỉ lệ, nên chỉ cách này mới giữ cửa sổ nằm vắt ngang hai
    /// màn hình khỏi to nhỏ khác nhau; iPad phải phóng hình lên nên kém nét hơn.
    /// </summary>
    public static (int Width, int Height) MatchedSize(int width, int height, int laptopScale)
    {
        int percent = Math.Min(laptopScale, 200);
        return (width * percent / 200 & ~1, height * percent / 200 & ~1);
    }

    public static Box Bounds(IEnumerable<Box> boxes)
    {
        var all = boxes.ToList();
        int left = all.Min(b => b.X), top = all.Min(b => b.Y);
        return new(left, top, all.Max(b => b.Right) - left, all.Max(b => b.Bottom) - top);
    }
}
