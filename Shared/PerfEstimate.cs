using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Desensitizer
{
 // Rolling average of measured seconds per section per reviewer (one reviewer
 // pass over one section). Only the numbers are kept, never any text.
 public sealed class PerfTimingTracker
 {
  private readonly Queue<double> samples=new Queue<double>();
  private readonly object gate=new object();
  public int Window {get;}
  public PerfTimingTracker(int window=20){Window=Math.Max(1,window);}

  public int Count{get{lock(gate){return samples.Count;}}}

  // seconds is the time one section took across reviewerPasses reviewer passes.
  public void Add(double seconds,int reviewerPasses=1)
  {
   if(double.IsNaN(seconds)||double.IsInfinity(seconds)||seconds<=0||reviewerPasses<1)return;
   lock(gate)
   {
    samples.Enqueue(seconds/reviewerPasses);
    while(samples.Count>Window)samples.Dequeue();
   }
  }

  public double? AverageSecondsPerPass{get{lock(gate){return samples.Count==0?null:samples.Average();}}}
 }

 // Human-readable estimate shown before a long scan. All numbers are estimates:
 // with no measurements it uses deliberately conservative defaults, and says so.
 public static class PerfEstimate
 {
  // Measured defaults for one reviewer pass over one review section of about 1000 characters,
  // as a fixed cost per pass plus a cost per 1000 characters.
  //  - CPU (the shipped runtime): about 50 s on a 16-core desktop (synthetic benchmark, October 2026:
  //    1075 s for 21 Qwen section passes, 2562 s for 42 AI passes). This is the point estimate.
  //  - GPU (staged Vulkan runtime): about 8 s Regular and 7 s per AI pass (December 29 runs: 58 s and
  //    146 s for 7 sections). This is the low end of the range.
  public const double DefaultFixedSecondsPerPass=5;
  public const double DefaultSecondsPer1000Chars=45;
  public const double GpuFixedSecondsPerPass=1;
  public const double GpuSecondsPer1000Chars=7;
  // Detector engines run once per document before the reviewers (measured 12 to 30 s, 14 to 19 s in December).
  public const double DetectorSecondsLow=12;
  public const double DetectorSecondsHigh=20;
  // The final check runs the reviewers again over the exported text: one more full reviewer pass.
  public const double FinalCheckFactor=1.0;
  // Used when only the total text length is known.
  public const int AssumedSectionChars=1500;

  public sealed class Result
  {
   public int Sections {get;init;}
   public int Reviewers {get;init;}
   public double Seconds {get;init;}
   // The range shown to the user. Equal to Seconds when the estimate is measured.
   public double LowSeconds {get;init;}
   public double HighSeconds {get;init;}
   public bool Measured {get;init;}
   public string Text {get;init;}="";
  }

  public static Result FromTextLength(int textLength,int reviewers,PerfTimingTracker? tracker=null,bool includeFinalCheck=false)
  {
   var sections=Math.Max(0,textLength)==0?0:(int)Math.Ceiling(textLength/(double)AssumedSectionChars);
   return FromSections(Enumerable.Repeat(Math.Min(AssumedSectionChars,Math.Max(0,textLength)),sections).ToList(),reviewers,tracker,includeFinalCheck);
  }

  // includeFinalCheck adds the second reviewer pass the export runs over the exported text.
  // Measured averages cover reviewer passes only, so the detector time is added on top of them.
  public static Result FromSections(IReadOnlyList<int> sectionSizes,int reviewers,PerfTimingTracker? tracker=null,bool includeFinalCheck=false)
  {
   reviewers=Math.Max(0,reviewers);
   var sections=sectionSizes.Count;
   var measuredAverage=tracker?.AverageSecondsPerPass;
   var measured=measuredAverage.HasValue;
   double low,high;
   if(sections==0||reviewers==0){low=high=0;}
   else
   {
    var passes=1+(includeFinalCheck?FinalCheckFactor:0);
    if(measured)
    {
     low=high=(sections*reviewers*measuredAverage!.Value)*passes+DetectorSecondsHigh;
    }
    else
    {
     low=sectionSizes.Sum(size=>GpuFixedSecondsPerPass+Math.Max(0,size)/1000.0*GpuSecondsPer1000Chars)*reviewers*passes+DetectorSecondsLow;
     high=sectionSizes.Sum(size=>DefaultFixedSecondsPerPass+Math.Max(0,size)/1000.0*DefaultSecondsPer1000Chars)*reviewers*passes+DetectorSecondsHigh;
    }
   }
   var seconds=high;
   string text;
   if(sections==0||reviewers==0)text="Nothing to review.";
   else
   {
    var what=sections.ToString(CultureInfo.InvariantCulture)+(sections==1?" section":" sections")+" x "+reviewers.ToString(CultureInfo.InvariantCulture)+(reviewers==1?" reviewer":" reviewers");
    text="about "+what+", roughly "+(measured?FormatDuration(seconds):FormatRange(low,high))+(includeFinalCheck?" including the final check":"")+(measured?"":" (first estimate, may differ)");
   }
   return new Result{Sections=sections,Reviewers=reviewers,Seconds=seconds,LowSeconds=low,HighSeconds=high,Measured=measured,Text=text};
  }

  // "4 to 25 min" or "40 min to 2 h 5 min"; one value when both ends round to the same text.
  public static string FormatRange(double lowSeconds,double highSeconds)
  {
   // A fast low end reads better as "1 min" than as "under 1 min" inside a range.
   if(highSeconds>=60&&lowSeconds<60)lowSeconds=60;
   var low=FormatDuration(lowSeconds);
   var high=FormatDuration(highSeconds);
   if(low==high)return high;
   if(low.EndsWith(" min",StringComparison.Ordinal)&&high.EndsWith(" min",StringComparison.Ordinal)&&!low.Contains(" h ")&&!high.Contains(" h "))
    return low.Substring(0,low.Length-4)+" to "+high;
   return low+" to "+high;
  }

  // Rounds so it never claims false precision: whole minutes under 10 minutes,
  // 5 minute steps up to an hour and beyond.
  public static string FormatDuration(double seconds)
  {
   if(double.IsNaN(seconds)||seconds<=0)return "under 1 min";
   if(seconds<60)return "under 1 min";
   var minutes=seconds/60.0;
   int rounded=minutes<10?(int)Math.Round(minutes,MidpointRounding.AwayFromZero):(int)(Math.Round(minutes/5.0,MidpointRounding.AwayFromZero)*5);
   if(rounded<1)rounded=1;
   if(rounded<60)return rounded.ToString(CultureInfo.InvariantCulture)+" min";
   var hours=rounded/60;var rest=rounded%60;
   return rest==0?hours.ToString(CultureInfo.InvariantCulture)+" h":hours.ToString(CultureInfo.InvariantCulture)+" h "+rest.ToString(CultureInfo.InvariantCulture)+" min";
  }
 }
}
