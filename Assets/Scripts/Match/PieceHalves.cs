using System.Collections.Generic;
using UnityEngine;

// What a game piece's two halves are, read off its own meshes — and a goal's stack in the form
// MatchRules scores.
//
// Every piece is two half-meshes, each with ONE material embedded in the field FBX and named by its
// colour (XID_Opaque<R><G><B>_...): a pin's halves are red, blue or yellow; a cup has one dark grey
// (opaque) half and one clear half (the FBX's Glazing material, made see-through by the Transparent
// Material Tool). The match-load prefabs carry the same materials. So a half's material NAME says
// what it is, and its renderer's bounds say where it is — bounds being the only position a phone can
// read, because the field meshes are not CPU-readable in a build.
public static class PieceHalves
{
    public enum Look { Unknown, Red, Blue, Yellow, Opaque, Clear }

    // The colour in each material's name (red 210,38,48; blue 0,119,200; yellow 206,220,0; dark grey
    // 37,40,42), and the FBX's glass material for a cup's clear half.
    private static readonly (string token, Look look)[] Names =
    {
        ("Opaque2103848", Look.Red), ("Opaque0119200", Look.Blue), ("Opaque2062200", Look.Yellow),
        ("Opaque374042", Look.Opaque), ("Glazing", Look.Clear),
    };

    private static readonly Dictionary<Material, Look> LookOf = new Dictionary<Material, Look>();
    private static readonly List<MeshRenderer> Renderers = new List<MeshRenderer>();
    private static readonly List<Rigidbody> Seated = new List<Rigidbody>();

    public static Look Classify(Material material)
    {
        if (material == null) return Look.Unknown;
        if (LookOf.TryGetValue(material, out Look cached)) return cached;
        Look look = Look.Unknown;
        string name = material.name;
        foreach ((string token, Look l) in Names)
            if (name.Contains(token)) { look = l; break; }
        LookOf[material] = look;
        return look;
    }

    // The piece's two halves, the lower one along `up` first. False unless it has exactly two
    // halves this knows. (No piece holds another: a match load's cup and pin are siblings.)
    public static bool TryRead(Rigidbody piece, Vector3 up, out Look lower, out Look upper)
    {
        lower = upper = Look.Unknown;
        if (piece == null) return false;
        piece.GetComponentsInChildren(false, Renderers);
        int found = 0;
        float lowerHeight = 0f;
        foreach (MeshRenderer r in Renderers)
        {
            Look look = Classify(r.sharedMaterial);
            if (look == Look.Unknown) continue;
            float height = Vector3.Dot(r.bounds.center, up);
            if (found == 0) { lower = look; lowerHeight = height; }
            else if (height < lowerHeight) { upper = lower; lower = look; lowerHeight = height; }
            else upper = look;
            found++;
        }
        return found == 2;
    }

    // The piece as one entry of a stack: a pin by the colours of its lower and upper halves, a cup by
    // which way its opaque half faces. False if it is neither.
    public static bool TryStackPiece(Rigidbody piece, Vector3 up, out MatchRules.StackPiece stackPiece)
    {
        stackPiece = default;
        if (!TryRead(piece, up, out Look lower, out Look upper)) return false;
        if (IsColour(lower) && IsColour(upper))
        {
            stackPiece = MatchRules.StackPiece.Pin(ColourOf(lower), ColourOf(upper));
            return true;
        }
        bool cup = (lower == Look.Opaque && upper == Look.Clear) || (lower == Look.Clear && upper == Look.Opaque);
        if (cup) stackPiece = MatchRules.StackPiece.Cup(opaqueBelow: lower == Look.Opaque);
        return cup;
    }

    // A goal's stack, bottom first: the pieces in their places on it, ending at the first one it
    // cannot read (nothing above an unknown piece can be judged).
    public static void ReadGoal(GoalStackMagnet goal, List<MatchRules.StackPiece> into)
    {
        into.Clear();
        if (goal == null || goal.stackAnchor == null) return;
        goal.SeatedPieces(Seated);
        Vector3 up = goal.stackAnchor.up;
        foreach (Rigidbody piece in Seated)
        {
            if (!TryStackPiece(piece, up, out MatchRules.StackPiece p)) break;
            into.Add(p);
        }
    }

    private static bool IsColour(Look look) => look == Look.Red || look == Look.Blue || look == Look.Yellow;

    private static FieldColour ColourOf(Look look)
        => look == Look.Red ? FieldColour.Red : look == Look.Blue ? FieldColour.Blue : FieldColour.Yellow;
}
