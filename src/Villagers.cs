using System;
using System.Collections.Generic;
using DiceKingdoms.Interface;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Seasons;

// The game's villagers (one at each cottage) wander about by themselves. This gives them work in the seasons: in
// autumn they rake fallen leaves into heaps by their house, in winter they shovel snow off the ground around it and
// tread paths through the drifts, and they step out of the way of a cursor sweeping past fast. They work with what they
// already carry (the game's own swing of their tool, slowed into strokes). The game keeps walking them; we only hand
// them a place to go, when to stay, and when to run.
internal static class Villagers
{
    enum Job { Free, Going, Raking, Digging, Fleeing }

    sealed class Man
    {
        public InhabitantVisual Iv;
        public Transform T, Body;
        public Quaternion BodyRest;
        public Vector3 Home, Heap, Target, Last;
        public Unity.Mathematics.float2 Step;   // our target as the game's path has it
        public Job Job;
        public float Until, NextThink, NextScare, NextLook, Phase, NextStroke;
        public bool Leaning;
    }

    static readonly Dictionary<IntPtr, Man> Men = new();
    static readonly List<IntPtr> Gone = new();
    static readonly System.Random R = new();
    static float Rnd => (float)R.NextDouble();
    static float _nextScan;
    public static int Count => Men.Count;
    public static IEnumerable<InhabitantVisual> All { get { foreach (var m in Men.Values) if (m.Iv != null) yield return m.Iv; } }
    static readonly int Attack = Animator.StringToHash("attack"), AttackSpeed = Animator.StringToHash("attack-speed");
    public static int Raked, Shovelled;

    public static void Clear()
    {
        foreach (var m in Men.Values) Release(m);
        Men.Clear();
    }

    static void Release(Man m)
    {
        if (m.Leaning && m.Body != null) m.Body.localRotation = m.BodyRest;
        m.Leaning = false;
    }

    static void Scan(float t)
    {
        if (t < _nextScan) return;
        _nextScan = t + 3f;
        Gone.Clear();
        foreach (var pair in Men) if (pair.Value.Iv == null) Gone.Add(pair.Key);
        foreach (var k in Gone) Men.Remove(k);
        foreach (var iv in Object.FindObjectsOfType<InhabitantVisual>())
        {
            if (iv == null || Men.ContainsKey(iv.Pointer)) continue;
            var t0 = iv.transform;
            var body = iv.animator != null ? iv.animator.transform : null;
            Vector3 home = HomeOf(t0, t0.position);
            // The heap goes a little way off, to the side of where the villager first stood.
            float a = Rnd * Mathf.PI * 2f;
            var heap = home + new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * (0.5f + Rnd * 0.3f);
            if (!Ground.Solid(heap, out _)) heap = home;
            Men[iv.Pointer] = new Man
            {
                Iv = iv, T = t0, Body = body, BodyRest = body != null ? body.localRotation : Quaternion.identity,
                Home = home, Heap = heap, Last = home, NextThink = t + Rnd * 2f, Phase = Rnd * 10f,
            };
        }
    }

    public static void Frame(float dt, float t)
    {
        if (!Plugin.Villagers.Value) return;
        Scan(t);
        if (Men.Count == 0) return;
        foreach (var m in Men.Values)
        {
            if (m.Iv == null) continue;
            // Raking and digging: bent over the work, a stroke of the tool they carry every second or so (the game's own
            // swing, slowed down), the body dipping into each stroke.
            if (m.Job is Job.Raking or Job.Digging)
            {
                if (m.Body != null && View.Visible(m.Last, 0.5f))
                {
                    var an = m.Iv.animator;
                    if (an != null && t > m.NextStroke)
                    {
                        m.NextStroke = t + (m.Job == Job.Digging ? 1.05f : 0.85f) + Rnd * 0.25f;
                        an.SetFloat(AttackSpeed, m.Job == Job.Digging ? 0.5f : 0.6f);
                        an.SetTrigger(Attack);
                    }
                    float since = (m.NextStroke - t);
                    float dip = Mathf.Clamp01(1f - since) * Mathf.Clamp01(since * 3f);
                    m.Body.localRotation = m.BodyRest * Quaternion.Euler(8f + dip * (m.Job == Job.Digging ? 12f : 7f), 0f, 0f);
                    m.Leaning = true;
                }
            }
            else if (m.Leaning) Release(m);
            if (t < m.NextThink) continue;
            m.NextThink = t + 0.25f;
            Plugin.Try("villager", () => Think(m, t));
        }
    }

    static void Think(Man m, float t)
    {
        Vector3 pos = m.T.position;
        // The game reuses its villagers: one can be moved to a new cottage, even on another island. Home is the cottage
        // it belongs to; the heap moves along with it.
        var home = HomeOf(m.T, m.Home);
        if ((home - m.Home).sqrMagnitude > 1f)
        {
            m.Heap += home - m.Home;
            m.Home = home;
            if (m.Job != Job.Free) { m.Job = Job.Free; Release(m); }
        }
        bool walked = (pos - m.Last).sqrMagnitude > 0.0009f;
        m.Last = pos;
        var season = Looks.Shown;
        if (walked && season == SeasonKind.Winter) Drifts.Tread(pos);

        // A cursor sweeping past fast: run a little way from it.
        if (Plugin.Mouse.Value && t > m.NextScare && Time.time - Trees.CursorT < 0.3f && Trees.CursorSpeed > 2.5f)
        {
            var away = pos - Trees.CursorGround; away.y = 0f;
            if (away.sqrMagnitude < 0.8f * 0.8f)
            {
                m.NextScare = t + 1.2f;
                var dir = away.sqrMagnitude > 1e-4f ? away.normalized : new Vector3(Rnd - 0.5f, 0f, Rnd - 0.5f).normalized;
                for (int tries = 0; tries < 5; tries++)
                {
                    var to = pos + Quaternion.AngleAxis((tries % 2 == 0 ? 1 : -1) * tries * 30f, Vector3.up) * dir * (1.2f + Rnd * 0.6f);
                    if (!Ground.Solid(to, out float y)) continue;
                    Go(m, new Vector3(to.x, y, to.z), true);
                    m.Job = Job.Fleeing;
                    m.Until = t + 3f;
                    return;
                }
            }
        }

        switch (m.Job)
        {
            case Job.Fleeing:
            case Job.Going:
            {
                // The game has sent the villager somewhere of its own (to the fields, to the castle): let it go.
                if (GameTookOver(m)) { m.Job = Job.Free; m.NextLook = t + 4f; break; }
                var d = m.Target - pos; d.y = 0f;
                bool there = d.sqrMagnitude < 0.2f * 0.2f || m.Iv.path == null || m.Iv.path.Count == 0;
                if (m.Job == Job.Going && there)
                {
                    m.Job = season == SeasonKind.Winter ? Job.Digging : Job.Raking;
                    m.Until = t + 3.5f + Rnd * 2.5f;
                    m.NextStroke = t + 0.2f;
                    Stay(m, m.Until - t + 0.5f);
                    // Face the heap while working, so the sway reads as a rake pulling toward it.
                    break;
                }
                if (t > m.Until) m.Job = Job.Free;
                break;
            }
            case Job.Raking:
            {
                if (t > m.Until || GameTookOver(m)) { m.Job = Job.Free; m.NextLook = t + 0.3f; break; }
                int n = Litter.Rake(pos + Forward(m) * 0.15f, 0.36f, 3, m.Heap);
                Raked += n;
                break;
            }
            case Job.Digging:
            {
                if (t > m.Until || GameTookOver(m)) { m.Job = Job.Free; m.NextLook = t + 0.3f; break; }
                var away = pos - m.Home; away.y = 0f;
                var side = away.sqrMagnitude > 0.01f ? away.normalized : Forward(m);
                if (Drifts.Dig(pos + Forward(m) * 0.18f, pos + side * 0.55f + Forward(m) * 0.1f) > 0f) Shovelled++;
                break;
            }
            case Job.Free:
            {
                if (t < m.NextLook) break;
                m.NextLook = t + 0.8f + Rnd * 1.2f;
                // Only while you build, when the game just has them stroll about (at the harvest it sends them to the
                // fields, in combat to the castle), and near home; and not always: now and then they just stroll.
                if (DiceModders.ModCore.ModCore.Match.Phase != DiceModders.ModCore.MatchPhase.Build) break;
                var fromHome = pos - m.Home; fromHome.y = 0f;
                if (fromHome.sqrMagnitude > 10f * 10f) break;
                if (Rnd < 0.08f) break;
                Vector3 work;
                bool found = season == SeasonKind.Winter
                    ? Drifts.NearestDeep(m.Home, 5f, out work)
                    : Litter.Nearest(m.Home, 10f, out work);
                if (!found) break;
                // Leaves go onto a heap beside the work (the nearest heap there, if one is already started).
                if (season != SeasonKind.Winter && (m.Heap - work).sqrMagnitude > 1.2f * 1.2f)
                {
                    float a = Rnd * Mathf.PI * 2f;
                    var heap = work + new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * (0.4f + Rnd * 0.2f);
                    m.Heap = Ground.Solid(heap, out _) ? heap : work;
                }
                var to = work - (work - pos).normalized * 0.12f;
                Go(m, new Vector3(to.x, work.y, to.z), false);
                m.Job = Job.Going;
                m.Until = t + 12f;
                break;
            }
        }
    }

    // Test command: a villager to look at.
    static int _pick;
    public static bool Some(out Vector3 at)
    {
        at = default;
        var list = new List<Man>(Men.Values);
        if (list.Count == 0) return false;
        at = list[_pick++ % list.Count].T.position;
        return true;
    }

    // Test command: what each villager is doing.
    public static void Report()
    {
        foreach (var m in Men.Values)
        {
            if (m.Iv == null) continue;
            var p = m.T.position;
            string anim = "";
            var an = m.Iv.animator;
            if (an != null && an.isActiveAndEnabled)
            {
                var st = an.GetCurrentAnimatorStateInfo(0);
                anim = $", animation {(st.IsName("attack") ? "attack" : st.IsName("idle") ? "idle" : st.IsName("walk") ? "walk" : st.IsName("run") ? "run" : st.shortNameHash.ToString())} {st.normalizedTime % 1f:0.00}";
            }
            Plugin.L.LogInfo($"Villager at ({p.x:0.00}, {p.z:0.00}) home ({m.Home.x:0.00}, {m.Home.z:0.00}): {m.Job}, path {m.Iv.path?.Count}, sleep {m.Iv.sleepUntil - Time.time:0.0} s, run {m.Iv.run}{anim}");
        }
    }

    // The cottage a villager belongs to (it is "Cottage <civ>/Visual/Inhabitant ..."); the king has none and keeps the
    // place where he was first seen.
    static Vector3 HomeOf(Transform t, Vector3 fallback)
    {
        for (var p = t.parent; p != null; p = p.parent)
            if (p.name.StartsWith("Cottage", StringComparison.Ordinal)) return p.position;
        return fallback;
    }

    static Vector3 Forward(Man m)
    {
        var f = m.T.forward; f.y = 0f;
        return f.sqrMagnitude > 1e-4f ? f.normalized : Vector3.forward;
    }

    // The game's paths are in the island's own coordinates (from its corner), not the world's.
    static Unity.Mathematics.float2 Local(Vector3 world)
    {
        var grid = Ground.At(world);
        Vector3 o = grid != null ? grid.transform.position : Vector3.zero;
        return new Unity.Mathematics.float2(world.x - o.x, world.z - o.z);
    }

    static void Go(Man m, Vector3 to, bool run)
    {
        var iv = m.Iv;
        var path = iv.path;
        if (path == null || Ground.At(to) == null) return;
        path.Clear();
        m.Step = Local(to);
        path.Enqueue(m.Step);
        iv.run = run;
        iv.sleepUntil = 0f;
        m.Target = to;
    }

    // Our walk is one step to our target, and our work is standing still: anything else in the path is the game's.
    static bool GameTookOver(Man m)
    {
        var path = m.Iv.path;
        if (path == null || path.Count == 0) return false;
        if (path.Count > 1) return true;
        var next = path.Peek();
        float dx = next.x - m.Step.x, dz = next.y - m.Step.y;
        return dx * dx + dz * dz > 0.01f || m.Job is Job.Raking or Job.Digging;
    }

    static void Stay(Man m, float seconds)
    {
        var iv = m.Iv;
        iv.path?.Clear();
        iv.run = false;
        iv.sleepUntil = Time.time + seconds;
    }
}
