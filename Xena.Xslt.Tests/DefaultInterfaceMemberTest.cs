// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using System.Reflection;

namespace Xena.Xslt.Tests;

/// <summary>
/// A class that declares a method of the name of a default interface method, but of another signature, does not
/// override it: the default runs. Every such method must implement the interface member.
/// </summary>
[TestClass]
public sealed class DefaultInterfaceMemberTest
{
    [TestMethod]
    public void NoMethodMissesTheDefaultMemberOfItsName()
    {
        var problems = new List<string>();
        foreach (var assembly in new[] { typeof(XsltCompiler).Assembly, typeof(DefaultInterfaceMemberTest).Assembly })
            foreach (var type in assembly.GetTypes().Where(t => t.IsClass && !t.IsAbstract))
                foreach (var iface in type.GetInterfaces())
                {
                    var map = type.GetInterfaceMap(iface);
                    for (var i = 0; i < map.InterfaceMethods.Length; ++i)
                    {
                        var member = map.InterfaceMethods[i];
                        if (member.IsAbstract || map.TargetMethods[i].DeclaringType != iface)
                            continue;
                        // The default body runs: does the class declare a method of that name?
                        var name = member.Name;
                        // in the class or any of its base classes (a method of an abstract base misses the default as well)
                        var own = new List<MethodInfo>();
                        for (var t = type; t != null && t != typeof(object); t = t.BaseType)
                            own.AddRange(t.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                                .Where(m => m.Name == name || m.Name.EndsWith("." + name, StringComparison.Ordinal)));
                        foreach (var m in own)
                            problems.Add(type.FullName + "." + m.Name + " does not implement " + iface.Name + "." + name);
                    }
                }
        Assert.IsEmpty(problems, string.Join("\n", problems));
    }
}
