using System;
using System.IO;
using System.Text;
using UnityEngine;

// Runs MasterMemoryChecks in a player that was started with "-mastermemorycheck <file>": the result goes to the file
// and the process ends with the number of checks that failed as its exit code. A player that is started without the
// argument does nothing of this.
//
//     MasterMemoryCheck.exe -batchmode -nographics -mastermemorycheck result.txt
//
// The editor runs the same checks through MasterMemoryCheckEditor.
public static class MasterMemoryCheckRunner
{
    public const string Argument = "-mastermemorycheck";

    public static string ScriptingBackend
    {
        get
        {
#if ENABLE_IL2CPP
            return "IL2CPP";
#else
            return "Mono";
#endif
        }
    }

    // The checks, with a first line that says where they ran. Returns the number that failed, or -1 if they did not get
    // through.
    public static int Run(StringBuilder log)
    {
        log.AppendLine("MasterMemory checks, Unity " + Application.unityVersion + ", " + Application.platform + ", " + ScriptingBackend
            + (Application.isEditor ? ", in the editor" : ", in a player"));

        int failed;
        try
        {
            failed = MasterMemoryChecks.Run(log);
        }
        catch (Exception ex)
        {
            log.AppendLine("FAILED  the checks did not get through");
            log.AppendLine(ex.ToString());
            return -1;
        }

        log.AppendLine(failed == 0 ? "all passed" : failed + " failed");
        return failed;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void RunInPlayer()
    {
        if (Application.isEditor)
        {
            return;
        }

        var args = Environment.GetCommandLineArgs();
        var at = Array.IndexOf(args, Argument);
        if (at < 0)
        {
            return;
        }

        var log = new StringBuilder();
        var failed = Run(log);

        var path = at + 1 < args.Length ? args[at + 1] : Path.Combine(Application.persistentDataPath, "mastermemorycheck.txt");
        File.WriteAllText(path, log.ToString());
        Debug.Log(log.ToString());
        Application.Quit(failed == 0 ? 0 : 1);
    }
}
