using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace Desensitizer
{
 // Finds "(ABC)" style introductions printed right after each occurrence of a detected name.
 // The earlier code copied the rest of the document with Substring for every occurrence. This
 // reads only a bounded window, and gives the same answer as the full copy in every case:
 //  - the introduction pattern is anchored, deterministic and spans at most 18 non-whitespace
 //    characters, so a match found inside the window is exactly the match the full text gives;
 //  - a window with 19 or more non-whitespace characters and no match cannot be followed by a
 //    longer match, so the failure is final;
 //  - anything else (a window that is mostly whitespace and cut short) falls back to the full copy.
 public static class IntroductionWindow
 {
  public const int WindowLength=256;
  private const int MaxMatchNonWhitespace=18;

  public static bool TryRead(string text,int start,out string acronym,out bool quoted)
  {
   var remaining=text.Length-start;
   if(remaining>WindowLength)
   {
    var window=text.Substring(start,WindowLength);
    if(CompanyIdentity.TryReadIntroduction(window,out acronym,out quoted))return true;
    var nonWhitespace=0;
    foreach(var character in window)
    {
     if(!char.IsWhiteSpace(character)&&++nonWhitespace>MaxMatchNonWhitespace)return false;
    }
   }
   return CompanyIdentity.TryReadIntroduction(text.Substring(start),out acronym,out quoted);
  }

  // Every introduction after an occurrence of the name, in document order. The result depends
  // only on the name's text, so equal names share one scan.
  public static List<(string Value,bool Quoted)> Find(string text,string name,Dictionary<string,List<(string Value,bool Quoted)>> cache)
  {
   if(cache.TryGetValue(name,out var cached))return cached;
   var found=new List<(string Value,bool Quoted)>();
   foreach(Match occurrence in Regex.Matches(text,Regex.Escape(name),RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(500)))
   {
    if(TryRead(text,occurrence.Index+occurrence.Length,out var value,out var quoted))found.Add((value,quoted));
   }
   cache[name]=found;
   return found;
  }
 }
}
