using System.Text.RegularExpressions;

namespace Desensitizer
{
 // .NET keeps only 15 compiled-pattern lookups by default. Names and values build their
 // patterns per call, so a project with many mappings rebuilt the same patterns again and
 // again. A larger cache changes speed only, never what a pattern matches.
 public static class RegexCacheSetup
 {
  public const int Size=4096;

  public static void Apply()
  {
   if(Regex.CacheSize<Size)Regex.CacheSize=Size;
  }
 }
}
