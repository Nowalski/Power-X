using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using PowerX.Core.Processes;

namespace PowerX.Core.Startup;

public sealed record ScheduledStartupTask(string Path, string Name, bool Enabled, string Action, string Author);

/// <summary>
/// Logon- and boot-triggered scheduled tasks, via the Task Scheduler 2.0 COM API
/// (<c>Schedule.Service</c>). These are a common autostart mechanism Task Manager's
/// Startup tab does not show.
/// </summary>
[SupportedOSPlatform("windows")]
public static class ScheduledTasks
{
    public static IReadOnlyList<ScheduledStartupTask> Enumerate()
    {
        var result = new List<ScheduledStartupTask>();
        dynamic? svc = null;
        try
        {
            var type = Type.GetTypeFromProgID("Schedule.Service");
            if (type is null) return result;
            svc = Activator.CreateInstance(type);
            svc!.Connect();
            Walk(svc.GetFolder("\\"), result);
        }
        catch (Exception)
        {
            // Task Scheduler unavailable / access denied — return what we have.
        }
        finally
        {
            Release(svc);
        }
        return result.OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Current enabled state of one task, or null if it does not exist / cannot be read.</summary>
    public static bool? GetEnabled(string taskPath)
        => WithTask(taskPath, task => (bool?)(bool)task.Enabled, onError: () => null);

    /// <summary>The task's registration XML, or null if it does not exist / cannot be read.</summary>
    internal static string? GetXml(string taskPath)
        => WithTask(taskPath, task => (string?)(string)task.Xml, onError: () => null);

    public static ActionResult SetEnabled(string taskPath, bool enabled)
        => WithTask(taskPath,
            task => { task.Enabled = enabled; return ActionResult.Ok; },
            onError: ex => ActionResult.Fail(WhyNotChanged(ex, taskPath, Diagnostics.PrivilegeCheck.IsElevated())));

    /// <summary>Why a task could not be switched. PowerX normally is elevated, where "administrator
    /// rights required" is no answer: some tasks belong to Windows alone.</summary>
    internal static string WhyNotChanged(Exception ex, string path, bool elevated) =>
        ex is UnauthorizedAccessException or System.Reflection.TargetInvocationException { InnerException: UnauthorizedAccessException }
            ? elevated ? $"Windows does not let administrators change {path}." : $"Administrator rights required for {path}."
            : ex.Message;

    /// <summary>
    /// Toggle several tasks over a single Task Scheduler connection. Returns the first failure,
    /// or Ok if every task (that exists) was set. It used to return Ok whatever happened, so a
    /// task the caller was not allowed to change looked switched.
    /// </summary>
    public static ActionResult SetEnabledMany(IEnumerable<string> taskPaths, bool enabled)
    {
        dynamic? svc = null;
        try
        {
            var type = Type.GetTypeFromProgID("Schedule.Service");
            if (type is null) return ActionResult.Fail("Task Scheduler is not available.");
            svc = Activator.CreateInstance(type);
            svc!.Connect();
            dynamic connected = svc;

            return SetEach(taskPaths, path =>
            {
                dynamic? folder = null, task = null;
                try
                {
                    int slash = path.LastIndexOf('\\');
                    folder = connected.GetFolder(slash <= 0 ? "\\" : path[..slash]);
                    task = folder.GetTask(path[(slash + 1)..]);
                    task.Enabled = enabled;
                }
                finally { Release(task); Release(folder); }
            });
        }
        catch (UnauthorizedAccessException) { return ActionResult.Fail("Windows refused access to Task Scheduler."); }
        catch (Exception ex) { return ActionResult.Fail(ex.Message); }
        finally { Release(svc); }
    }

    /// <summary>Runs <paramref name="setOne"/> for every path, carrying on past failures. A task
    /// that does not exist is skipped; the first other failure is what is returned.</summary>
    internal static ActionResult SetEach(IEnumerable<string> taskPaths, Action<string> setOne)
    {
        ActionResult? first = null;
        foreach (var path in taskPaths)
        {
            try { setOne(path); }
            catch (Exception ex) when (StartupDelay.IsNotFound(ex)) { /* task gone: nothing to set */ }
            catch (Exception ex)
            {
                string why = WhyNotChanged(ex, path, Diagnostics.PrivilegeCheck.IsElevated());
                first ??= ActionResult.Fail(why == ex.Message ? $"{path}: {why}" : why);
            }
        }
        return first ?? ActionResult.Ok;
    }

    private static T WithTask<T>(string taskPath, Func<dynamic, T> body, Func<T> onError)
        => WithTask(taskPath, body, _ => onError());

    private static T WithTask<T>(string taskPath, Func<dynamic, T> body, Func<Exception, T> onError)
    {
        dynamic? svc = null, folder = null, task = null;
        try
        {
            var type = Type.GetTypeFromProgID("Schedule.Service");
            if (type is null) return onError(new InvalidOperationException("Task Scheduler is not available."));
            svc = Activator.CreateInstance(type);
            svc!.Connect();

            int slash = taskPath.LastIndexOf('\\');
            folder = svc.GetFolder(slash <= 0 ? "\\" : taskPath[..slash]);
            task = folder.GetTask(taskPath[(slash + 1)..]);
            return body(task);
        }
        catch (Exception ex)
        {
            return onError(ex);
        }
        finally
        {
            Release(task); Release(folder); Release(svc);
        }
    }

    private static void Release(object? com)
    {
        if (com is not null && Marshal.IsComObject(com))
        {
            try { Marshal.FinalReleaseComObject(com); } catch (Exception) { /* already released */ }
        }
    }

    private static void Walk(dynamic folder, List<ScheduledStartupTask> into)
    {
        try
        {
            foreach (dynamic task in folder.GetTasks(1)) // 1 = TASK_ENUM_HIDDEN
            {
                try
                {
                    // One COM call for the whole definition (see TaskXml for why): walking
                    // Definition/Triggers/Actions/RegistrationInfo per task instead cost ~860 ms
                    // across this machine's 262 tasks, against ~110 ms for the XML.
                    var parsed = TaskXml.Parse((string)task.Xml);
                    if (parsed is null || !parsed.IsLogonOrBoot) continue;

                    into.Add(new ScheduledStartupTask(
                        Path: (string)task.Path,
                        Name: (string)task.Name,
                        Enabled: (bool)task.Enabled,   // the live state, not the definition's copy
                        Action: parsed.Action,
                        Author: parsed.Author));
                }
                catch (Exception) { /* skip this task */ }
                finally { Release(task); }
            }

            foreach (dynamic sub in folder.GetFolders(0))
            {
                Walk(sub, into);
                Release(sub);
            }
        }
        catch (Exception) { /* folder not accessible */ }
    }
}
