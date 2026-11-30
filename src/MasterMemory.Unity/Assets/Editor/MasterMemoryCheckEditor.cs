using System;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

// The entry points for the command line. Each ends the editor with exit code 0 when all went well.
//
//     Unity.exe -batchmode -projectPath . -executeMethod MasterMemoryCheckEditor.RunInEditor -mastermemorycheck result.txt
//     Unity.exe -batchmode -projectPath . -executeMethod MasterMemoryCheckEditor.BuildIl2Cpp
//     Build/IL2CPP/MasterMemoryCheck.exe -batchmode -nographics -mastermemorycheck result.txt
//
//     Unity.exe -batchmode -projectPath . -executeMethod MasterMemoryCheckEditor.BuildIl2CppStrippedHigh
//     Build/IL2CPP-High/MasterMemoryCheck.exe -batchmode -nographics -mastermemorycheck result.txt
//
// The builds set the scripting backend, and the stripping level where they name one, in the player settings.
public static class MasterMemoryCheckEditor
{
    [MenuItem("MasterMemory/Run Checks In Editor")]
    public static void RunInEditorFromMenu()
    {
        var log = new StringBuilder();
        MasterMemoryCheckRunner.Run(log);
        Debug.Log(log.ToString());
    }

    public static void RunInEditor()
    {
        var log = new StringBuilder();
        var failed = MasterMemoryCheckRunner.Run(log);

        var args = Environment.GetCommandLineArgs();
        var at = Array.IndexOf(args, MasterMemoryCheckRunner.Argument);
        if (at >= 0 && at + 1 < args.Length)
        {
            File.WriteAllText(args[at + 1], log.ToString());
        }
        Debug.Log(log.ToString());
        EditorApplication.Exit(failed == 0 ? 0 : 1);
    }

    public static void BuildIl2Cpp()
    {
        Build(ScriptingImplementation.IL2CPP);
    }

    // IL2CPP with the most managed code stripped that Unity strips: what a release build for a phone is often set to.
    public static void BuildIl2CppStrippedHigh()
    {
        Build(ScriptingImplementation.IL2CPP, ManagedStrippingLevel.High);
    }

    public static void BuildMono()
    {
        Build(ScriptingImplementation.Mono2x);
    }

    // stripping: null leaves the level as the project has it
    static void Build(ScriptingImplementation backend, ManagedStrippingLevel? stripping = null)
    {
        PlayerSettings.SetScriptingBackend(BuildTargetGroup.Standalone, backend);
        if (stripping != null)
        {
            PlayerSettings.SetManagedStrippingLevel(BuildTargetGroup.Standalone, stripping.Value);
        }

        var name = (backend == ScriptingImplementation.IL2CPP ? "IL2CPP" : "Mono") + (stripping != null ? "-" + stripping.Value : "");
        Debug.Log("MasterMemoryCheck build (" + name + "): managed stripping level " + PlayerSettings.GetManagedStrippingLevel(BuildTargetGroup.Standalone));
        var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
        {
            scenes = new[] { "Assets/Scenes/Main.unity" },
            locationPathName = "Build/" + name + "/MasterMemoryCheck.exe",
            target = BuildTarget.StandaloneWindows64,
            options = BuildOptions.None,
        });

        var summary = report.summary;
        Debug.Log("MasterMemoryCheck build (" + name + "): " + summary.result + ", " + summary.totalErrors + " errors, " + summary.outputPath);
        EditorApplication.Exit(summary.result == BuildResult.Succeeded ? 0 : 1);
    }
}
