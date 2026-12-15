using System.Collections.Generic;
using Newtonsoft.Json;

// Mirrors the JSON written by the "SFS Career Tech Tree Builder" and Career Workbench.
namespace CareerMode.Core
{
    public class TechTreeFile
    {
        [JsonProperty("format")]   public string Format;
        [JsonProperty("economy")]  public EconomyData Economy;
        [JsonProperty("elements")] public List<TreeElement> Elements = new List<TreeElement>();
    }

    public class TreeElement
    {
        [JsonProperty("name_ID")]        public string NameId;
        [JsonProperty("parent_Name_ID")] public string ParentNameId;
        [JsonProperty("anchor")]         public Anchor Anchor;
        [JsonProperty("kind")]           public string Kind;           // "tile" or "part"
        [JsonProperty("also_requires")]  public List<string> AlsoRequires;
        [JsonProperty("parts")]          public List<TreePart> Parts = new List<TreePart>();
        [JsonProperty("partId")]         public string PartId;         // only for kind == "part"
        [JsonProperty("science_cost")]   public double ScienceCost;
        [JsonProperty("gate")]           public Gate Gate;
        [JsonProperty("gate_text")]      public List<string> GateText;
    }

    public class Anchor { [JsonProperty("x")] public float X; [JsonProperty("y")] public float Y; }

    public class TreePart
    {
        [JsonProperty("id")]     public string Id;      // variant id used by the builder, e.g. "Fuel Tank@4"
        [JsonProperty("name")]   public string Name;
        [JsonProperty("cost_k")] public double CostK = -1.0;   // thousands of $ per launch
    }

    /// <summary>One unlock requirement group. All reqs in a gate must be satisfied.</summary>
    public class Gate { [JsonProperty("reqs")] public List<GateReq> Reqs = new List<GateReq>(); }

    public class GateReq
    {
        [JsonProperty("t")]    public string T;
        [JsonProperty("list")] public List<List<string>> List;
        [JsonProperty("n")]    public int N;
        [JsonProperty("sit")]  public string Sit;
        [JsonProperty("incl")] public List<string> Incl;
        [JsonProperty("of")]   public List<string> Of;
    }

    public class EconomyData
    {
        [JsonProperty("difficulty")]          public string Difficulty = "Realistic";
        [JsonProperty("ascent_leo_mps")]      public double AscentLeoMps = 4500;
        [JsonProperty("recovery_only")]       public bool RecoveryOnly = true;
        [JsonProperty("starting_funds_k")]    public double StartingFundsK = 100;
        [JsonProperty("repeat_fraction")]     public double RepeatFraction = 0.40;
        [JsonProperty("max_repeats")]         public int MaxRepeats = 4;
        [JsonProperty("situation_mult")]      public Dictionary<string, double> SituationMult;
        [JsonProperty("systems")]             public Dictionary<string, List<string>> Systems;
        [JsonProperty("bodies")]              public Dictionary<string, BodyEconomy> Bodies;
        [JsonProperty("vab_levels")]          public List<VabLevel> VabLevels;
        [JsonProperty("recovery_refund")]     public RecoveryRefund RecoveryRefund;
        [JsonProperty("challenge_rewards_k")] public Dictionary<string, double> ChallengeRewardsK;
        [JsonProperty("repeatable_missions")] public Dictionary<string, RepeatableMissionConfig> RepeatableMissions;
    }

    public class RepeatableMissionConfig
    {
        [JsonProperty("title")]       public string Title;
        [JsonProperty("description")] public string Description;
        [JsonProperty("planet")]      public string Planet;
        [JsonProperty("situation")]   public string Situation; // "flyby", "orbit", "landed"
        [JsonProperty("reward_k")]    public double RewardK;
        [JsonProperty("max_repeats")] public int MaxRepeats = 5;
        [JsonProperty("decay")]       public double Decay = 0.72;
    }

    public class BodyEconomy
    {
        [JsonProperty("dv")]           public Dictionary<string, double> Dv;
        [JsonProperty("sci")]          public Dictionary<string, double> Sci;
        [JsonProperty("rate_k_per_t")] public Dictionary<string, double> RateKPerT;
        [JsonProperty("system")]       public string System;
    }

    public class VabLevel
    {
        [JsonProperty("level")]          public int Level;
        [JsonProperty("name")]           public string Name;
        [JsonProperty("max_parts")]      public int MaxParts;
        [JsonProperty("upgrade_cost_k")] public double UpgradeCostK;
    }

    public class RecoveryRefund
    {
        [JsonProperty("at_space_center")]    public double AtSpaceCenter = 0.90;
        [JsonProperty("elsewhere_on_earth")] public double ElsewhereOnEarth = 0.65;
        [JsonProperty("other_body")]         public double OtherBody = 0.0;
    }
}
