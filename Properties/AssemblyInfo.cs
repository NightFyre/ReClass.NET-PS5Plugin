using System.Reflection;
using System.Runtime.InteropServices;

[assembly: AssemblyTitle("ReClass.NET PS5 Plugin")]
[assembly: AssemblyDescription("PS5Debug remote process memory provider")]
[assembly: AssemblyCompany("NightFyre")]
[assembly: AssemblyProduct("ReClass.NET Plugin")]
[assembly: ComVisible(false)]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.1.0.0")]

#if TETZKAT_RECLASS
[assembly: System.Runtime.Versioning.SupportedOSPlatform("windows6.1")]
#endif
