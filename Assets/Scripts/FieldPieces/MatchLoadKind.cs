using UnityEngine;

// What a match load is: a pin and a cup nested together, a pin alone or a cup alone (the manual lets
// them go in "separately or nested together", SG11), with each piece either way up. The pin is the
// loader's alliance colour at one end and yellow at the other; the cup is grey at one end and clear at
// the other. So eight loads: four stacks, two pins, two cups.
//
// A stack is the cup at the bottom with the pin in its upper end, as the match-load prefabs hold it, or
// FLIPPED (PinBottom, Connor 2026-12-07): the pin at the bottom with the cup on its upper end, the same
// four ways up. The picker's flip switch turns all four stacks over at once (MatchLoadSettings.PinBottom);
// a pin or a cup alone has nothing to flip.
public enum MatchLoadPieces { Stack, Pin, Cup }

public readonly struct MatchLoadKind
{
    public readonly MatchLoadPieces Pieces;
    public readonly bool ColourUp;   // the pin's alliance-coloured end up, else its yellow end
    public readonly bool GreyUp;     // the cup's grey end up, else its clear end
    public readonly bool PinBottom;  // a stack with the pin at the bottom and the cup on it, else the cup at the bottom

    private MatchLoadKind(MatchLoadPieces pieces, bool colourUp, bool greyUp, bool pinBottom = false)
    {
        Pieces = pieces;
        ColourUp = colourUp;
        GreyUp = greyUp;
        PinBottom = pieces == MatchLoadPieces.Stack && pinBottom;
    }

    public bool HasPin => Pieces != MatchLoadPieces.Cup;
    public bool HasCup => Pieces != MatchLoadPieces.Pin;

    // This load with its stack the cup-bottom way (false) or flipped, pin at the bottom (true). A pin or
    // a cup alone comes back as it is.
    public MatchLoadKind WithPinBottom(bool pinBottom) => new MatchLoadKind(Pieces, ColourUp, GreyUp, pinBottom);

    // In the order the picker shows them. The first is what the loaders always dropped: the
    // match-load prefabs hold the cup grey end down with the pin's yellow end in its clear end.
    public static readonly MatchLoadKind[] All =
    {
        new MatchLoadKind(MatchLoadPieces.Stack, true, false),
        new MatchLoadKind(MatchLoadPieces.Stack, true, true),
        new MatchLoadKind(MatchLoadPieces.Stack, false, false),
        new MatchLoadKind(MatchLoadPieces.Stack, false, true),
        new MatchLoadKind(MatchLoadPieces.Pin, true, false),
        new MatchLoadKind(MatchLoadPieces.Pin, false, false),
        new MatchLoadKind(MatchLoadPieces.Cup, false, false),
        new MatchLoadKind(MatchLoadPieces.Cup, false, true),
    };

    // Which way up each piece is, in words: "Pin: red up", "Cup: clear up".
    public string PinWords(string colour) => $"Pin: {(ColourUp ? colour : "yellow")} up";
    public string CupWords => $"Cup: {(GreyUp ? "grey" : "clear")} up";

    // A stack's two lines, the top piece first: the pin over the cup, or the cup over the pin.
    public string StackWords(string colour) => PinBottom ? $"{CupWords}\n{PinWords(colour)}" : $"{PinWords(colour)}\n{CupWords}";

    public override string ToString() => Pieces == MatchLoadPieces.Stack
                                           ? $"{PinWords("colour")}, {CupWords}{(PinBottom ? ", pin at the bottom" : "")}"
                                       : Pieces == MatchLoadPieces.Pin ? PinWords("colour") : CupWords;
}

// Makes a freshly spawned match-load prefab (a cup and a pin, siblings) into the load asked for: takes
// off the piece it doesn't want and turns a piece end for end where it is the wrong way up.
//
// END FOR END means half a turn about a level line through the piece's middle, and WHICH level line
// matters. The pieces are six-sided: the pin's collider boxes sit at every 60 degrees round it and the
// cup's walls likewise. Half a turn about most level lines lands those boxes somewhere new, and in a
// stack a pin box then sits up to 0.18 units inside a cup wall, which physics throws apart on the first
// step. Half a turn about one of the lines that maps the piece's own boxes back onto themselves keeps
// every box where a box was, so a turned stack overlaps no more than the prefab's own (0.02-0.03).
// That line is found from the boxes themselves rather than written down, so it stays right whatever
// way the loader aims the prefab.
public static class MatchLoadShaper
{
    public static void Apply(GameObject load, MatchLoadKind kind)
    {
        Rigidbody pin = null, cup = null;
        foreach (Rigidbody body in load.GetComponentsInChildren<Rigidbody>())
        {
            if (body.name.StartsWith("Pin")) pin = body;
            else if (body.name.StartsWith("Cup")) cup = body;
        }
        float bottom = Mathf.Min(pin != null ? Lowest(pin) : float.MaxValue, cup != null ? Lowest(cup) : float.MaxValue);

        if (!kind.HasPin) Remove(ref pin);
        if (!kind.HasCup) Remove(ref cup);

        // A flipped stack is the prefab's stack turned over as one: each piece is first turned to the
        // OTHER way up from the one asked for, and turning the pair over then puts both right.
        bool flip = kind.PinBottom && pin != null && cup != null;
        bool colourUp = kind.ColourUp != flip, greyUp = kind.GreyUp != flip;
        if (pin != null && PieceHalves.TryRead(pin, Vector3.up, out _, out PieceHalves.Look pinTop) &&
            (pinTop != PieceHalves.Look.Yellow) != colourUp)
            Turn(pin);
        if (cup != null && PieceHalves.TryRead(cup, Vector3.up, out _, out PieceHalves.Look cupTop) &&
            (cupTop == PieceHalves.Look.Opaque) != greyUp)
            Turn(cup);

        // Over as one: half a turn of both pieces about the CUP's own line (so the cup's walls land where
        // its walls were), which carries the pin round with it, nested exactly as it was. Then down (or up)
        // to put the stack's new bottom, the pin's lower end, where its old bottom was.
        if (flip)
        {
            Vector3 line = Line(cup, out Vector3 middle);
            cup.transform.RotateAround(middle, line, 180f);
            pin.transform.RotateAround(middle, line, 180f);
            Vector3 drop = Vector3.up * (bottom - Mathf.Min(Lowest(pin), Lowest(cup)));
            cup.transform.position += drop;
            pin.transform.position += drop;
        }

        // A piece alone goes down to where the stack's bottom was, the mouth of the loader, rather than
        // hanging where it sat in the stack.
        Rigidbody alone = kind.Pieces == MatchLoadPieces.Pin ? pin : kind.Pieces == MatchLoadPieces.Cup ? cup : null;
        if (alone != null) alone.transform.position += Vector3.up * (bottom - Lowest(alone));
    }

    // Half a turn about the level line through the piece's middle that maps its boxes onto themselves:
    // of the lines a degree apart, the one that leaves each box's corners nearest the corners of some
    // box that was there. Whole boxes, not just their centres, because a box's size and turn matter as
    // much as where it sits. The middle is the corners' average. The line found is kept for the next
    // piece of the same name turned the same way, which every load from one loader is.
    public static void Turn(Rigidbody piece)
    {
        if (piece.GetComponentsInChildren<BoxCollider>().Length == 0) return;
        Vector3 line = Line(piece, out Vector3 middle);
        piece.transform.RotateAround(middle, line, 180f);
    }

    // The level line Turn turns `piece` about, and the middle it goes through.
    private static Vector3 Line(Rigidbody piece, out Vector3 middle)
    {
        BoxCollider[] boxes = piece.GetComponentsInChildren<BoxCollider>();
        middle = Vector3.zero;
        if (boxes.Length == 0) return Vector3.right;
        var corners = new Vector3[boxes.Length * 8];
        for (int b = 0; b < boxes.Length; b++)
            for (int c = 0; c < 8; c++)
            {
                Vector3 local = boxes[b].center + Vector3.Scale(boxes[b].size * 0.5f,
                    new Vector3((c & 1) == 0 ? -1f : 1f, (c & 2) == 0 ? -1f : 1f, (c & 4) == 0 ? -1f : 1f));
                corners[b * 8 + c] = boxes[b].transform.TransformPoint(local);
                middle += corners[b * 8 + c] / corners.Length;
            }

        var key = (piece.name, piece.transform.rotation);
        if (!Lines.TryGetValue(key, out Vector3 bestLine))
        {
            float bestMiss = float.MaxValue;
            var turned = new Vector3[8];
            for (int degrees = 0; degrees < 180; degrees++)
            {
                float a = degrees * Mathf.Deg2Rad;
                var line = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a));
                float miss = 0f;
                for (int b = 0; b < boxes.Length && miss < bestMiss; b++)
                {
                    for (int c = 0; c < 8; c++) turned[c] = middle + Turned(corners[b * 8 + c] - middle, line);
                    float nearestBox = float.MaxValue;
                    for (int o = 0; o < boxes.Length; o++)
                    {
                        float boxMiss = 0f;
                        for (int c = 0; c < 8 && boxMiss < nearestBox; c++)
                        {
                            float nearest = float.MaxValue;
                            for (int k = 0; k < 8; k++) nearest = Mathf.Min(nearest, (turned[c] - corners[o * 8 + k]).sqrMagnitude);
                            boxMiss += nearest;
                        }
                        nearestBox = Mathf.Min(nearestBox, boxMiss);
                    }
                    miss += nearestBox;
                }
                if (miss < bestMiss) { bestMiss = miss; bestLine = line; }
            }
            Lines[key] = bestLine;
        }
        return bestLine;
    }

    private static readonly System.Collections.Generic.Dictionary<(string, Quaternion), Vector3> Lines =
        new System.Collections.Generic.Dictionary<(string, Quaternion), Vector3>();

    // v after half a turn about the unit `line`.
    private static Vector3 Turned(Vector3 v, Vector3 line) => 2f * Vector3.Dot(v, line) * line - v;

    // The lowest point of the piece's boxes, worked out from the boxes themselves: a collider's bounds
    // lag a transform written this frame until physics next syncs.
    public static float Lowest(Rigidbody piece)
    {
        float lowest = float.MaxValue;
        foreach (BoxCollider box in piece.GetComponentsInChildren<BoxCollider>())
        {
            Transform t = box.transform;
            Vector3 half = Vector3.Scale(box.size, t.lossyScale) * 0.5f;
            float below = Mathf.Abs(t.right.y) * half.x + Mathf.Abs(t.up.y) * half.y + Mathf.Abs(t.forward.y) * half.z;
            lowest = Mathf.Min(lowest, t.TransformPoint(box.center).y - below);
        }
        return lowest;
    }

    private static void Remove(ref Rigidbody piece)
    {
        if (piece == null) return;
        piece.gameObject.SetActive(false);   // gone from every lookup at once, whenever the object itself goes
        if (Application.isPlaying) Object.Destroy(piece.gameObject);
        else Object.DestroyImmediate(piece.gameObject);
        piece = null;
    }
}
