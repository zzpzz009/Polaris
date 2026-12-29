namespace SkillCenter;

internal static class LedgerTests
{
    public static void Run(string dir)
    {
        var entry=Path.Combine(dir,"Demo");
        var skill=new Skill(new("Demo",dir),"Demo","demo","","",entry,entry,false,[],[]);
        var file=Path.Combine(dir,"observations.json");
        var failures=new List<string>();
        void Check(bool success,string detail)
        {
            Console.WriteLine((success?"OK ":"FAIL ")+detail);
            if(!success)failures.Add(detail);
        }
        Ledger Open()
        {
            var ledger=new Ledger(dir);
            ledger.Load();
            if(ledger.Error!=null)throw new IOException(ledger.Error);
            return ledger;
        }

        Open().Save(skill,"client",1,"seed");
        var first=Open();
        var second=Open();
        var observation=first.Items.Single();
        Check(observation.Describe(skill).Contains("已核实加载路径"),"exact entrance and physical path");
        Check(observation.Describe(skill with {Path=entry.ToLowerInvariant()}).Contains("待复验"),
            "case-only entrance change invalidates observation");
        Check(observation.Describe(skill with {Physical=entry.ToLowerInvariant()}).Contains("待复验"),
            "case-only physical change invalidates observation");

        first.Save(skill,"client",2,"first");
        second.Save(skill,"client",3,"second");
        Check(second.Items.Select(o=>o.Proof).SequenceEqual(["seed","first","second"]) &&
            Open().Items.SequenceEqual(second.Items),"saving a stale list preserves both sessions");

        var previous=Open().Items;
        var writers=Enumerable.Range(0,8).Select(_=>Open()).ToArray();
        try{Parallel.For(0,writers.Length,i=>writers[i].Save(skill,"client",2,$"concurrent-{i}"));}
        catch(AggregateException e){Check(false,e.Message);}
        var actual=Open().Items;
        Check(actual.Take(previous.Count).SequenceEqual(previous) && actual.Count==previous.Count+writers.Length &&
            writers.Select((_,i)=>$"concurrent-{i}").All(p=>actual.Any(o=>o.Proof==p)),
            "concurrent saves preserve all records exactly once");

        var valid=File.ReadAllText(file);
        foreach(var damaged in new[]{"[","[null]","[{\"Path\":\"demo\"}]" }){
            File.WriteAllText(file,valid);
            var stale=Open();
            File.WriteAllText(file,damaged);
            var rejected=false;
            try{stale.Save(skill,"client",1,"unsafe");}
            catch(Exception e) when(e is IOException or InvalidDataException or System.Text.Json.JsonException){rejected=true;}
            Check(rejected && File.ReadAllText(file)==damaged && stale.Items.SequenceEqual(actual),
                "save refuses damaged file after load "+damaged);
        }
        if(failures.Count>0)throw new InvalidOperationException(string.Join(", ",failures));
    }
}
