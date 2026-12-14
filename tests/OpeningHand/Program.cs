using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using OpeningHand;

if (args.FirstOrDefault() == "--probe")
{
    string data = Path.GetFullPath(args[1]);
    AssemblyLoadContext.Default.Resolving += (_, name) =>
    {
        string path = Path.Combine(data, name.Name + ".dll");
        return File.Exists(path) ? AssemblyLoadContext.Default.LoadFromAssemblyPath(path) : null;
    };
    var assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.GetFullPath(args[2]));
    var preferenceType = assembly.GetType("OpeningHand.Preferences", true)!;
    const string legacy = """{"AutoSort":false,"Hotkey":{"Keycode":65,"Ctrl":true}}""";
    object previous = JsonSerializer.Deserialize(legacy, preferenceType)!;
    object key = preferenceType.GetProperty("Hotkey")!.GetValue(previous)!;
    if ((bool)preferenceType.GetProperty("AutoSort")!.GetValue(previous)!
        || !(bool)key.GetType().GetProperty("Ctrl")!.GetValue(key)!
        || (int)preferenceType.GetProperty("FlashMs")!.GetValue(previous)! != 400
        || (uint)preferenceType.GetProperty("CostDownRgb")!.GetValue(previous)! != 0x5CFF7Au
        || (uint)preferenceType.GetProperty("CostUpRgb")!.GetValue(previous)! != 0xFF6157u)
        throw new Exception("Old settings did not retain their values and receive default flash settings.");
    const string custom = """{"CostDownRgb":1193046,"CostUpRgb":11259375,"FlashMs":900,"RunButtonX":0.2,"RunButtonY":0.7}""";
    object settings = JsonSerializer.Deserialize(custom, preferenceType)!;
    if (JsonSerializer.Deserialize(JsonSerializer.Serialize(settings, preferenceType), preferenceType)?.Equals(settings) != true)
        throw new Exception("Custom settings did not survive saving and loading.");
    Console.WriteLine("PASS: legacy settings migration and custom flash and button position settings round trip.");
    foreach (string flag in new[] { "ShowInRun", "SortLateDraws", "InsertLateDraws" })
        if ((bool)preferenceType.GetProperty(flag)!.GetValue(previous)!)
            throw new Exception($"Expected {flag} off for an existing installation.");
    var insertOnly = JsonSerializer.Deserialize("""{"InsertLateDraws":true,"SortLateDraws":false}""", preferenceType)!;
    var normalized = preferenceType.GetMethod("Normalize", BindingFlags.Instance | BindingFlags.NonPublic)!
        .Invoke(insertOnly, null)!;
    if (!(bool)preferenceType.GetProperty("SortLateDraws")!.GetValue(normalized)!)
        throw new Exception("Insert mode did not force-enable mid-turn draw sorting.");
    Console.WriteLine("PASS: optional modes default off and insert mode requires draw sorting.");
    var shows = preferenceType.GetMethod("ShowsRunButton", BindingFlags.Instance | BindingFlags.NonPublic)!;
    bool Shows(object prefs, bool map, bool combat) => (bool)shows.Invoke(prefs, [map, combat])!;
    var enabledLegacy = JsonSerializer.Deserialize("""{"ShowInCombat":true}""", preferenceType)!;
    var mapOnly = JsonSerializer.Deserialize("""{"ShowInCombat":true,"ShowDuringCombat":false}""", preferenceType)!;
    var combatOnly = JsonSerializer.Deserialize("""{"ShowInCombat":true,"ShowOnMap":false}""", preferenceType)!;
    if (Shows(previous, true, false) || Shows(previous, false, true)
        || !Shows(enabledLegacy, true, false) || !Shows(enabledLegacy, false, true)
        || !Shows(mapOnly, true, false) || Shows(mapOnly, false, true)
        || Shows(combatOnly, true, false) || !Shows(combatOnly, false, true)
        || Shows(enabledLegacy, false, false))
        throw new Exception("Run settings entry was visible in the wrong context.");
    Console.WriteLine("PASS: map and combat visibility are independent, and the legacy setting is preserved.");
    var patchSet = assembly.GetType("OpeningHand.PatchSet", true)!;
    var locManager = AssemblyLoadContext.Default.LoadFromAssemblyName(new AssemblyName("sts2"))
        .GetType("MegaCrit.Sts2.Core.Localization.LocManager", true)!;
    var languages = (IEnumerable<string>)locManager.GetProperty("Languages")!.GetValue(null)!;
    Console.WriteLine("Game languages: " + string.Join(", ", languages));
    patchSet.GetMethod("Validate", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, null);
    Console.WriteLine("PASS: all required game methods and fields resolve against installed assembly.");
    // Only managed hooks are installed in this disposable process. No engine or save is started.
    var mod = assembly.GetType("OpeningHand.Mod", true)!;
    mod.GetMethod("Initialize")!.Invoke(null, null);
    bool enabled = (bool)mod.GetField("Enabled", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
    if (!enabled) throw new Exception("Harmony patch probe failed; inspect OpeningHand.log.");
    var harmonyType = AssemblyLoadContext.Default.LoadFromAssemblyName(new AssemblyName("0Harmony")).GetType("HarmonyLib.Harmony")!;
    var patched = (System.Collections.IEnumerable)harmonyType.GetMethod("GetAllPatchedMethods")!.Invoke(null, null)!;
    int count = 0;
    foreach (MethodBase method in patched)
    {
        Console.WriteLine("PATCHED: " + method.DeclaringType!.Name + "." + method.Name);
        count++;
    }
    if (count != 13) throw new Exception($"Expected 13 patched methods, got {count}.");
    Console.WriteLine("PASS: 13 Harmony targets installed successfully in managed probe.");
    return;
}

int passed = 0;
void Test(string name, Action action)
{
    action(); passed++; Console.WriteLine("PASS: " + name);
}
void Same(IReadOnlyList<Card> actual, params Card[] expected)
{
    if (!actual.SequenceEqual(expected, ReferenceEqualityComparer.Instance))
        throw new Exception("Wrong order: " + string.Join(", ", actual.Select(c => c.Name)));
}
Card C(string name) => new(name);
void Draw(HandOrder<Card> order, Card card, int type, int cost, int kind = 0)
{
    order.Enter(card, type, kind, cost, identity: card.Name); order.MarkDrawn(card);
}

Test("type before cost, all five types", () =>
{
    var o = new HandOrder<Card>(); o.Begin([]);
    var curse=C("curse" ); var power=C("power"); var attack=C("attack"); var skill=C("skill"); var status=C("status");
    Draw(o,curse,4,0); Draw(o,power,2,0); Draw(o,attack,0,9); Draw(o,skill,1,0); Draw(o,status,3,0); o.Finish();
    Same(o.Display, attack,skill,power,status,curse);
});
Test("numeric ascending, X then no numeric cost regardless of playability", () =>
{
    var o = new HandOrder<Card>(); o.Begin([]);
    var none=C("none"); var x=C("X"); var two=C("2"); var zero=C("0");
    Draw(o,none,0,-1,2); Draw(o,x,0,0,1); Draw(o,two,0,2); Draw(o,zero,0,0); o.Finish();
    Same(o.Display,zero,two,x,none);
});
Test("ten identical-name cards remain ten distinct instances in original order", () =>
{
    var o = new HandOrder<Card>(); o.Begin([]);
    var cards=Enumerable.Range(0,10).Select(_=>C("Anger")).ToArray();
    foreach(var c in cards) Draw(o,c,0,0); o.Finish(); Same(o.Display,cards);
});
Test("retained, opening generated, sorted draw, then later appends", () =>
{
    var o=new HandOrder<Card>(); var r1=C("retain2"); var r2=C("retain1"); o.Begin([r1,r2]);
    var s=C("skill"); var g1=C("AI1"); var a=C("attack"); var g2=C("AI2"); var later=C("later0");
    Draw(o,s,1,1); o.Enter(g1,2,0,3); Draw(o,a,0,1); o.Enter(g2,0,0,0); o.Finish(); o.Enter(later,0,0,0);
    Same(o.Display,r1,r2,g1,g2,a,s,later);
});
Test("opening nested draws included, later nested draws appended", () =>
{
    var o=new HandOrder<Card>(); o.Begin([]);
    var status=C("status"); var a=C("nestedAttack"); var s=C("nestedSkill");
    Draw(o,status,3,0); Draw(o,a,0,1); Draw(o,s,1,0); o.Finish();
    var lateStatus=C("lateStatus"); var lateNested=C("lateNestedAttack");
    Draw(o,lateStatus,3,0); Draw(o,lateNested,0,0);
    Same(o.Display,a,s,status,lateStatus,lateNested);
});
Test("auto off preserves entry order; manual sort still includes retained, generated and late cards", () =>
{
    var o = new HandOrder<Card>();
    Card retained = C("retained"), generated = C("generated"), drawn = C("drawn");
    Card later = C("later"), appended = C("appended");
    o.Enter(retained, 0, 0, 4);
    retained.Cost = 0;
    o.Begin([retained]);
    o.Enter(generated, 1, 0, 0);
    Draw(o, drawn, 0, 2);
    o.Finish(autoSort: false);
    if (o.Opening || o.Committed) throw new Exception("Disabled auto sort committed a layout.");
    o.Enter(later, 0, 0, 1);
    Same(o.Display, retained, generated, drawn, later);
    if (!o.TryToggleSort(o.Display, out bool restored) || restored) throw new Exception("Expected initial sort.");
    Same(o.Display, later, drawn, retained, generated);
    o.Enter(appended, 0, 0, 0);
    Same(o.Display, later, drawn, retained, generated, appended);
    if (!o.TryToggleSort(o.Display, out restored) || restored) throw new Exception("New draw should start a fresh sort.");
    Same(o.Display, appended, later, drawn, retained, generated);
});
Test("hotkey restores the exact pre-sort visual order, including duplicate instances", () =>
{
    var o = new HandOrder<Card>();
    var first = C("Anger");
    var second = C("Anger");
    var skill = C("Skill");
    o.Enter(first, 0, 0, 0, identity: first.Name);
    o.Enter(second, 0, 0, 0, identity: second.Name);
    o.Enter(skill, 1, 0, 0);
    Card[] visible = [second, skill, first];
    if (!o.TryToggleSort(visible, out bool restored) || restored) throw new Exception("Expected sort.");
    Same(o.Display, first, second, skill);
    skill.Cost = 2;
    if (!o.TryToggleSort(o.Display, out restored) || !restored) throw new Exception("Expected restore.");
    Same(o.Display, visible);
    if (!o.TryToggleSort(o.Display, out restored) || restored) throw new Exception("Expected sort again.");
    Same(o.Display, first, second, skill);
});
Test("same-size hand replacement invalidates the saved order", () =>
{
    var o = new HandOrder<Card>();
    var skill = C("Skill");
    var attack = C("Attack");
    var other = C("Power");
    o.Enter(skill, 1, 0, 0);
    o.Enter(attack, 0, 0, 0);
    if (!o.TryToggleSort(o.Display, out _)) throw new Exception("Expected sort.");
    o.Leave(attack);
    o.Enter(other, 2, 0, 0);
    if (o.TryToggleSort([skill, attack], out _)) throw new Exception("Stale visual hand was accepted.");
    if (!o.TryToggleSort(o.Display, out bool restored) || restored) throw new Exception("Expected fresh sort after replacement.");
    Same(o.Display, skill, other);
});
Test("tail sort groups only mid-turn draws and preserves the other visible cards", () =>
{
    var o = new HandOrder<Card>();
    var opening = C("Opening skill");
    var generated = C("Generated attack");
    var last = C("New skill");
    var first = C("New attack");
    o.Begin([]);
    Draw(o, opening, 1, 1);
    o.Finish();
    o.Enter(last, 1, 0, 1); o.MarkDrawn(last, sortLate: true);
    o.Enter(generated, 0, 0, 0);
    o.Enter(first, 0, 0, 1); o.MarkDrawn(first, sortLate: true);
    if (o.TryApplyLateSort([opening, generated, first], insert: false))
        throw new Exception("Sorted before the visible hand was ready.");
    if (!o.TryApplyLateSort(o.Display, insert: false)) throw new Exception("Expected tail sort.");
    Same(o.Display, opening, generated, first, last);
});
Test("insert mode merges late draw with opening draws and leaves retained or generated cards outside the groups", () =>
{
    var o = new HandOrder<Card>();
    var retained = C("Retained");
    var generated = C("Generated");
    var a1 = C("Anger");
    var a2 = C("Anger");
    var skill = C("Skill");
    o.Begin([retained]);
    o.Enter(generated, 2, 0, 0);
    Draw(o, skill, 1, 1);
    Draw(o, a1, 0, 0);
    o.Finish();
    o.Enter(a2, 0, 0, 0, identity: a2.Name);
    o.MarkDrawn(a2, sortLate: true);
    if (!o.TryApplyLateSort(o.Display, insert: true)) throw new Exception("Expected insert sort.");
    Same(o.Display, retained, generated, a1, a2, skill);
});
Test("insert mode includes all cards classified by a prior manual sort", () =>
{
    var o = new HandOrder<Card>();
    var skill = C("Skill");
    var a1 = C("Attack 2");
    var a2 = C("Attack 1");
    o.Enter(skill, 1, 0, 1);
    o.Enter(a1, 0, 0, 2);
    if (!o.TryToggleSort(o.Display, out _)) throw new Exception("Expected manual sort.");
    o.Enter(a2, 0, 0, 1);
    o.MarkDrawn(a2, sortLate: true);
    if (!o.TryApplyLateSort(o.Display, insert: true)) throw new Exception("Expected insert sort.");
    Same(o.Display, a2, a1, skill);
});
Test("unknown types preserve entry order regardless of costs", () =>
{
    var o=new HandOrder<Card>(); o.Begin([]);
    var u1=C("unknown5");var u2=C("unknown0");var u3=C("unknownX");var a=C("attack");
    Draw(o,u1,5,5);Draw(o,u2,5,0);Draw(o,a,0,1);Draw(o,u3,5,0,1);o.Finish();
    Same(o.Display,a,u1,u2,u3);
});
Test("cost changes do not change entry snapshots", () =>
{
    var o=new HandOrder<Card>();o.Begin([]);var a=C("was3");var b=C("2");
    Draw(o,a,0,3);a.Cost=0;Draw(o,b,0,2);o.Finish();Same(o.Display,b,a);
    a.Cost=8;o.Finish();Same(o.Display,b,a);
});
Test("leave and re-entry replace snapshot and sequence", () =>
{
    var o=new HandOrder<Card>();o.Begin([]);var a=C("reenter0");var b=C("2");
    Draw(o,a,0,3);Draw(o,b,0,2);o.Leave(a);Draw(o,a,0,0);o.Finish();Same(o.Display,a,b);
    o.Leave(a);Draw(o,a,0,0);Same(o.Display,b,a);
});
Test("next turn retained order stays unchanged before newly sorted cards", () =>
{
    var o=new HandOrder<Card>();o.Begin([]);var a=C("a");var s=C("s");Draw(o,s,1,0);Draw(o,a,0,2);o.Finish();
    var retained=o.InDisplayOrder([s,a]).ToArray();o.Begin(retained);var fresh=C("fresh0");Draw(o,fresh,0,0);o.Finish();
    Same(o.Display,a,s,fresh);
});
Test("sorting waits until finish and finish is idempotent", () =>
{
    var o=new HandOrder<Card>();o.Begin([]);var s=C("s");var a=C("a");Draw(o,s,1,0);Draw(o,a,0,0);
    Same(o.Display,s,a);o.Finish();Same(o.Display,a,s);o.Finish();Same(o.Display,a,s);
});
Test("dragged card slot accounts only for present holders", () =>
{
    var o=new HandOrder<Card>();o.Begin([]);var a=C("a");var b=C("b");var c=C("c");var d=C("d");
    Draw(o,d,0,3);Draw(o,c,0,2);Draw(o,b,0,1);Draw(o,a,0,0);o.Finish();
    if(o.InsertIndex(c,[a,b,d])!=2 || o.InsertIndex(c,[b,d])!=1 || o.InsertIndex(a,[b,d])!=0)throw new Exception("Wrong gap");
    o.Leave(c);if(o.InsertIndex(c,[a,b,d])!=-1)throw new Exception("Played card kept a gap");
});
Test("backend array is never reordered", () =>
{
    var backend=new[]{C("skill"),C("attack")};var original=backend.ToArray();
    var o=new HandOrder<Card>();o.Begin([]);Draw(o,backend[0],1,0);Draw(o,backend[1],0,0);o.Finish();
    Same(backend,original);Same(o.Display,backend[1],backend[0]);
});
Test("finished or cancelled drag never resurrects gap while play object still exists", () =>
{
    var o=new HandOrder<Card>();o.Begin([]);var a=C("a");var b=C("b");
    Draw(o,b,0,1);Draw(o,a,0,0);o.Finish();
    if(o.DragIndex(b,[a],0)!=1)throw new Exception("Active drag did not follow sort");
    // NCardPlay.Finished clears _draggedHolderIndex=-1 synchronously, while the
    // play object and its model can remain valid/in-hand until the queued action executes.
    if(o.DragIndex(b,[a],-1)!=-1)throw new Exception("Completed play re-enabled drag");
    if(o.DragIndex(a,[b],-1)!=-1)throw new Exception("Cancelled play re-enabled drag");
});
Test("new battle resets old card instances", () =>
{
    var o=new HandOrder<Card>();o.Begin([]);var old=C("old");Draw(o,old,0,0);o.Finish();o.Begin([]);
    var fresh=C("fresh");Draw(o,fresh,1,1);o.Finish();Same(o.Display,fresh);if(o.Contains(old))throw new Exception("Stale card");
});
Test("nine Angers stay together with a Bully drawn between them", () =>
{
    var o=new HandOrder<Card>();o.Begin([]);
    var angers=Enumerable.Range(0,9).Select(_=>C("Anger")).ToArray();var bully=C("Bully");
    Draw(o,angers[0],0,0);Draw(o,angers[1],0,0);Draw(o,bully,0,0);
    foreach(var card in angers.Skip(2))Draw(o,card,0,0);
    o.Finish();Same(o.Display,[..angers,bully]);
});
Test("equal-cost model groups follow first occurrence, not alphabetical order", () =>
{
    var o=new HandOrder<Card>();o.Begin([]);var b1=C("Zulu");var a=C("Alpha");var b2=C("Zulu");
    Draw(o,b1,1,1);Draw(o,a,1,1);Draw(o,b2,1,1);o.Finish();Same(o.Display,b1,b2,a);
});
Test("same model at different entry costs is separated by cost priority", () =>
{
    var o=new HandOrder<Card>();o.Begin([]);var a2=C("Anger");var b1=C("Bully");var a0=C("Anger");
    Draw(o,a2,0,2);Draw(o,b1,0,1);Draw(o,a0,0,0);o.Finish();Same(o.Display,a0,b1,a2);
});
Test("retained, generated and later appended duplicates are not regrouped", () =>
{
    var o=new HandOrder<Card>();var r1=C("R");var r2=C("Rother");var r3=C("R");o.Begin([r1,r2,r3]);
    var g1=C("G");var g2=C("Gother");var g3=C("G");
    o.Enter(g1,0,0,0,identity:g1.Name);o.Enter(g2,0,0,0,identity:g2.Name);o.Enter(g3,0,0,0,identity:g3.Name);
    var a1=C("A");var b=C("B");var a2=C("A");Draw(o,a1,0,0);Draw(o,b,0,0);Draw(o,a2,0,0);o.Finish();
    var l1=C("A");var l2=C("L");var l3=C("A");Draw(o,l1,0,0);Draw(o,l2,0,0);Draw(o,l3,0,0);
    Same(o.Display,r1,r2,r3,g1,g2,g3,a1,a2,b,l1,l2,l3);
});
Test("unknown types keep entry order even when model IDs match", () =>
{
    var o=new HandOrder<Card>();o.Begin([]);var a1=C("UnknownA");var b=C("UnknownB");var a2=C("UnknownA");
    Draw(o,a1,5,0);Draw(o,b,5,0);Draw(o,a2,5,0);o.Finish();Same(o.Display,a1,b,a2);
});
Test("same ID never groups across types and missing IDs keep stable order", () =>
{
    var o=new HandOrder<Card>();o.Begin([]);var s=C("Same");var a=C("Same");var x=C("X");var y=C("Y");
    Draw(o,s,1,0);Draw(o,a,0,0);o.Enter(x,0,0,0);o.MarkDrawn(x);o.Enter(y,0,0,0);o.MarkDrawn(y);
    o.Finish();Same(o.Display,a,x,y,s);
});
Test("settings language distinguishes both Chinese scripts and follows game language IDs", () =>
{
    var expected = new Dictionary<string, string>
    {
        ["eng"] = "Hand Sorting Settings", ["zhs"] = "手牌整理设置", ["zht"] = "手牌整理設定",
        ["jpn"] = "手札整理の設定", ["kor"] = "손패 정리 설정",
        ["zh_Hans_CN"] = "手牌整理设置", ["zh_Hant_TW"] = "手牌整理設定",
        ["ja_JP"] = "手札整理の設定", ["ko_KR"] = "손패 정리 설정",
        ["fra"] = "Hand Sorting Settings"
    };
    foreach (var (id, title) in expected)
        if (SettingsText.ForLanguage(id).Title != title)
            throw new Exception($"Wrong settings language for {id}.");
});
Console.WriteLine($"All {passed} behavior checks passed.");

sealed class Card(string name)
{
    public readonly string Name=name;
    public int Cost;
}
