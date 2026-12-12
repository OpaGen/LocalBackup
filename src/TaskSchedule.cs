using System;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Xml.Linq;

namespace LocalBackup
{
    internal static class TaskSchedule
    {
        private const int CreateOrUpdate = 6;
        private const int InteractiveToken = 3;
        private static readonly XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";

        public static DateTime NextOccurrence(BackupSettings settings, DateTime now)
        {
            if (settings.Mode == ScheduleMode.Once)
                return settings.Date.Date.AddMinutes(settings.MinuteOfDay);

            DateTime time = now.Date.AddMinutes(settings.MinuteOfDay);
            if (settings.Mode == ScheduleMode.Weekly)
            {
                int days = ((int)settings.Day - (int)now.DayOfWeek + 7) % 7;
                time = time.AddDays(days);
                return time > now ? time : time.AddDays(7);
            }
            return time > now ? time : time.AddDays(1);
        }

        public static XElement Definition(BackupSettings settings, string executable, string sid, DateTime now, string profileId = null)
        {
            DateTime next = NextOccurrence(settings, now);
            if (next <= now) throw new ArgumentException("Выберите дату и время в будущем.");
            string start = next.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture);
            XElement trigger;
            if (settings.Mode == ScheduleMode.Once)
                trigger = Element("TimeTrigger", Element("StartBoundary", start));
            else
            {
                XElement recurrence = settings.Mode == ScheduleMode.Weekly
                    ? Element("ScheduleByWeek", Element("WeeksInterval", 1), Element("DaysOfWeek", Element(settings.Day.ToString())))
                    : Element("ScheduleByDay", Element("DaysInterval", 1));
                trigger = Element("CalendarTrigger", Element("StartBoundary", start), recurrence);
            }

            return Element("Task",
                Element("RegistrationInfo", Element("Description", "Local Backup — " + ProfileStore.DisplayName(settings))),
                Element("Triggers", trigger),
                Element("Principals", Element("Principal", new XAttribute("id", "LocalBackupUser"), Element("UserId", sid),
                    Element("LogonType", "InteractiveToken"), Element("RunLevel", "LeastPrivilege"))),
                Element("Settings", Element("MultipleInstancesPolicy", "IgnoreNew"),
                    Element("DisallowStartIfOnBatteries", false), Element("StopIfGoingOnBatteries", false),
                    Element("StartWhenAvailable", true), Element("ExecutionTimeLimit", "PT0S")),
                Element("Actions", new XAttribute("Context", "LocalBackupUser"),
                    Element("Exec", Element("Command", executable),
                        Element("Arguments", "--scheduled " + (profileId == null ? "" : profileId + " ") + settings.Revision))));
        }

        public static string Name(string sid, string profileId)
        {
            return "Local Backup - " + sid + (profileId == null ? "" : " - " + profileId);
        }

        public static void Apply(BackupSettings settings, string executable, string profileId = null)
        {
            try
            {
                using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
                {
                    string sid = identity.User.Value;
                    string taskName = Name(sid, profileId);
                    dynamic service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", true));
                    service.Connect();
                    dynamic folder = service.GetFolder("\\");
                    if (settings.Mode == ScheduleMode.Manual)
                    {
                        try { folder.DeleteTask(taskName, 0); }
                        catch (FileNotFoundException) { }
                        catch (COMException ex)
                        {
                            if (ex.ErrorCode != unchecked((int)0x80070002)) throw;
                        }
                    }
                    else
                    {
                        string xml = Definition(settings, executable, sid, DateTime.Now, profileId).ToString(SaveOptions.DisableFormatting);
                        folder.RegisterTask(taskName, xml, CreateOrUpdate, sid, null, InteractiveToken, null);
                    }
                }
            }
            catch (Exception ex)
            {
                throw new IOException("Планировщик заданий Windows: " + ex.Message, ex);
            }
        }

        private static XElement Element(string name, params object[] contents)
        {
            return new XElement(ns + name, contents);
        }
    }
}
