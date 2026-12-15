using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace LocalBackup
{
    internal sealed class MainForm : Form
    {
        private static readonly Color Canvas = Color.FromArgb(242, 246, 245);
        private static readonly Color Card = Color.White;
        private static readonly Color Input = Color.FromArgb(236, 243, 240);
        private static readonly Color Ink = Color.FromArgb(24, 43, 42);
        private static readonly Color Muted = Color.FromArgb(79, 104, 100);
        private static readonly Color Accent = Color.FromArgb(14, 111, 84);
        private static readonly Color Warning = Color.FromArgb(165, 63, 39);
        private static readonly Color Rail = Color.FromArgb(21, 46, 42);
        private static readonly CultureInfo Russian = CultureInfo.GetCultureInfo("ru-RU");
        private static readonly DayOfWeek[] Days = {
            DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday,
            DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday
        };

        private readonly ProfileStore profiles;
        private readonly System.Threading.SemaphoreSlim saveQueue = new System.Threading.SemaphoreSlim(1);
        private JobItem currentJob;
        private BackupSettings saved { get { return currentJob.Saved; } }
        private BackupReport report { get { return currentJob.Report; } }
        private BackupRules rules = new BackupRules();
        private bool loadingJobs = true;
        private int activeOperations;
        private bool loadingFolders;
        private int statisticsRequest;
        private int jobSelection;
        private int folderRequest;
        private System.Threading.CancellationTokenSource statisticsCancellation;
        private string historyLocation;

        private sealed class JobItem
        {
            public readonly AppState State;
            public BackupSettings Saved = new BackupSettings();
            public BackupSettings Draft;
            public BackupReport Report;
            public BackupProgress Progress;
            public string Name;
            public string Note = "";
            public bool Warning;
            public bool IsSaved;
            public bool Busy;
            public bool Polling;
            public int Operation;

            public JobItem(AppState state, string name) { State = state; Name = name; }
            public override string ToString() { return Name; }
        }

        private readonly TextBox jobName = new TextBox();
        private readonly Button addJob = MakeButton("+  Новое задание", 144, false);
        private readonly ListBox jobList = new ListBox
        {
            Dock = DockStyle.Fill, Margin = new Padding(1, 5, 1, 0), IntegralHeight = false,
            BackColor = Rail, ForeColor = Color.White, BorderStyle = BorderStyle.None, DrawMode = DrawMode.OwnerDrawFixed,
            AccessibleName = "Задания резервного копирования"
        };
        private readonly TextBox configurationLocation = new TextBox();
        private readonly TextBox source = new TextBox();
        private readonly TextBox target = new TextBox();
        private readonly CheckBox appendSourceName = new CheckBox
        {
            Text = "Добавлять имя папки-источника", Checked = true, Dock = DockStyle.Fill, Margin = Padding.Empty
        };
        private readonly ComboBox mode = new ComboBox();
        private readonly ComboBox day = new ComboBox();
        private readonly DateTimePicker date = new DateTimePicker();
        private readonly DateTimePicker time = new DateTimePicker();
        private readonly Button sourcePicker = MakeButton("Обзор…", 98, false);
        private readonly Button targetPicker = MakeButton("Обзор…", 98, false);
        private readonly Button save = MakeButton("Сохранить настройки", 178, false);
        private readonly Button run = MakeButton("Копировать сейчас", 168, true);
        private readonly Button details = MakeButton("Подробнее", 106, false);
        private readonly Button editRules = MakeButton("Правила копирования…", 174, false);
        private readonly Button openHistory = MakeButton("Открыть историю версий", 181, false);
        private readonly Label scheduleNote = MakeLabel("", 9, Muted);
        private readonly Label reportTitle = MakeLabel("Последний запуск", 12, Ink, true);
        private readonly Label runNote = MakeLabel("", 9, Muted);
        private readonly Label copied = MakeLabel("—", 18, Accent, true);
        private readonly Label existing = MakeLabel("—", 18, Ink, true);
        private readonly Label updated = MakeLabel("—", 18, Ink, true);
        private readonly Label removed = MakeLabel("—", 18, Ink, true);
        private readonly Label errors = MakeLabel("—", 18, Ink, true);
        private readonly Label title = MakeLabel("Резервное копирование", 22, Ink, true);
        private readonly Label subtitle = MakeLabel("Выберите папки и запустите копирование.", 10, Muted);
        private readonly Label destination = MakeLabel("", 10, Accent, true);
        private readonly Label progressNote = MakeLabel("Ожидание запуска", 10, Muted);
        private readonly Label progressPercent = MakeLabel("—", 10, Accent, true);
        private readonly ProgressBar copyProgress = new ProgressBar { Dock = DockStyle.Fill, Margin = Padding.Empty, AccessibleName = "Прогресс копирования" };
        private readonly Button backupTab = MakeButton("Копирование", 144, false);
        private readonly Button settingsTab = MakeButton("Настройки", 144, false);
        private readonly Button refresh = MakeButton("Обновить данные", 145, false);
        private readonly Label savedSource = MakeLabel("—", 10, Ink);
        private readonly Label savedTarget = MakeLabel("—", 10, Ink);
        private readonly Label sourceSize = MakeLabel("—", 20, Ink, true);
        private readonly Label targetSize = MakeLabel("—", 20, Ink, true);
        private readonly Label sourceFiles = MakeLabel("—", 10, Muted);
        private readonly Label targetFiles = MakeLabel("—", 10, Muted);
        private readonly Label lastSync = MakeLabel("—", 11, Ink, true);
        private readonly Label savedSchedule = MakeLabel("—", 11, Ink, true);
        private readonly Label savedRules = MakeLabel("—", 10, Ink);
        private readonly Timer timer = new Timer { Interval = 1200 };
        private readonly ToolTip paths = new ToolTip();
        private Control backupPage;
        private Control settingsPage;

        public MainForm(ProfileStore profiles)
        {
            this.profiles = profiles;
            Text = "Local Backup";
            ClientSize = new Size(1000, 707);
            MinimumSize = new Size(880, 744);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Canvas;
            ForeColor = Ink;
            Font = new Font("Segoe UI", 10);
            AutoScaleMode = AutoScaleMode.Dpi;

            var shell = MakeSingleRow(Padding.Empty, 2);
            shell.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 206));
            shell.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            shell.Controls.Add(Navigation(), 0, 0);

            var content = MakeTable(new Padding(24, 18, 24, 14), 1);
            content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            AddRow(content, Header(), 76);
            var pages = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
            backupPage = BackupPage();
            settingsPage = Dashboard();
            pages.Controls.Add(settingsPage);
            pages.Controls.Add(backupPage);
            int body = content.RowCount++;
            content.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            content.Controls.Add(pages, 0, body);
            shell.Controls.Add(content, 1, 0);
            Controls.Add(shell);

            sourcePicker.Click += async delegate { await ChooseFolder(source, "Выберите папку с исходными файлами."); };
            targetPicker.Click += async delegate { await ChooseFolder(target, "Выберите папку для резервных копий."); };
            source.TextChanged += delegate { if (!loadingFolders) ShowDestination(); };
            target.TextChanged += delegate { if (!loadingFolders) ShowDestination(); };
            appendSourceName.CheckedChanged += delegate { if (!loadingFolders) ShowDestination(); };
            backupTab.Click += delegate { SelectPage(false); };
            settingsTab.Click += delegate { SelectPage(true); };
            addJob.Click += delegate { AddJob(); };
            jobList.SelectedIndexChanged += delegate { ChangeJob((JobItem)jobList.SelectedItem); };
            jobList.DrawItem += DrawJob;
            refresh.Click += async delegate { await RefreshDashboard(); };
            mode.SelectedIndexChanged += delegate { UpdateInputs(); ShowSchedule(); };
            day.SelectedIndexChanged += delegate { ShowSchedule(); };
            date.ValueChanged += delegate { ShowSchedule(); };
            time.ValueChanged += delegate { ShowSchedule(); };
            run.Click += async delegate { await CopyNow(); };
            save.Click += async delegate { await SaveConfiguration(); };
            details.Click += delegate { ShowDetails(); };
            editRules.Click += delegate { EditRules(); };
            openHistory.Click += delegate { OpenHistory(); };
            FormClosing += delegate(object sender, FormClosingEventArgs e)
            {
                if (activeOperations != 0 && e.CloseReason == CloseReason.UserClosing)
                {
                    e.Cancel = true;
                    SetNote("Дождитесь завершения заданий перед закрытием окна.", false);
                }
            };
            timer.Tick += async delegate
            {
                ShowSchedule();
                await RefreshStatus(currentJob);
            };
            FormClosed += delegate { CancelDashboard(); timer.Dispose(); paths.Dispose(); };

            SelectPage(false);
            refresh.Enabled = false;
            UpdateInputs();
            Shown += async delegate { await LoadJobs(); };
            timer.Start();
        }

        private Control Header()
        {
            var header = MakeTable(Padding.Empty, 1);
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            AddRow(header, title, 39);
            AddRow(header, subtitle, 24);
            AddRow(header, new Panel(), 0);
            return header;
        }

        private Control Navigation()
        {
            var rail = MakeTable(new Padding(14, 23, 14, 14), 1);
            rail.BackColor = Rail;
            rail.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            var brand = MakeLabel("Local Backup", 15, Color.White, true);
            brand.Margin = new Padding(10, 0, 0, 9);
            AddRow(rail, brand, 61);
            foreach (Button button in new[] { backupTab, settingsTab })
            {
                button.Margin = new Padding(1, 3, 1, 3);
                button.TextAlign = ContentAlignment.MiddleLeft;
                button.Padding = new Padding(10, 0, 0, 0);
                button.ForeColor = Color.White;
                button.FlatAppearance.MouseOverBackColor = Color.FromArgb(47, 86, 74);
                button.FlatAppearance.MouseDownBackColor = Accent;
                AddRow(rail, button, 45);
            }
            var jobsHeading = MakeLabel("Задания", 10, Color.FromArgb(187, 211, 204), true);
            jobsHeading.Margin = new Padding(10, 4, 0, 0);
            AddRow(rail, jobsHeading, 42);
            addJob.ForeColor = Color.White;
            addJob.BackColor = Color.FromArgb(43, 74, 67);
            addJob.FlatAppearance.MouseOverBackColor = Color.FromArgb(53, 95, 83);
            addJob.FlatAppearance.MouseDownBackColor = Accent;
            addJob.TextAlign = ContentAlignment.MiddleLeft;
            addJob.Padding = new Padding(10, 0, 0, 0);
            addJob.Margin = new Padding(1, 2, 1, 3);
            AddRow(rail, addJob, 40);
            jobList.Font = new Font("Segoe UI", 10);
            jobList.ItemHeight = 34;
            int list = rail.RowCount++;
            rail.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            rail.Controls.Add(jobList, 0, list);
            return rail;
        }

        private Control BackupPage()
        {
            var panel = MakeTable(Padding.Empty, 1);
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            AddRow(panel, Folders(), 260);
            AddRow(panel, Schedule(), 123);
            AddRow(panel, LatestRun(), 150);
            AddRow(panel, Actions(), 59);
            AddRow(panel, new Panel(), 0);
            return panel;
        }

        private Control Folders()
        {
            TableLayoutPanel panel = MakeCard(1);
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            AddRow(panel, MakeLabel("Название задания", 10, Muted), 21);
            StyleInput(jobName, "Название задания");
            jobName.MaxLength = 100;
            AddRow(panel, jobName, 31);
            AddRow(panel, MakeLabel("Папки", 12, Ink, true), 23);
            AddRow(panel, MakeLabel("Источник", 10, Muted), 19);
            AddRow(panel, PathRow(source, sourcePicker, "Папка-источник"), 33);
            AddRow(panel, MakeLabel("Куда сохранить", 10, Muted), 22);
            AddRow(panel, PathRow(target, targetPicker, "Папка назначения"), 33);
            AddRow(panel, appendSourceName, 24);
            AddRow(panel, destination, 24);
            AddRow(panel, new Panel { TabStop = false }, 0);
            return panel;
        }

        private Control Schedule()
        {
            TableLayoutPanel panel = MakeCard(1);
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            var heading = MakeSingleRow(Padding.Empty, 2);
            heading.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            heading.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 174));
            heading.Controls.Add(MakeLabel("Расписание", 12, Ink, true), 0, 0);
            heading.Controls.Add(editRules, 1, 0);
            AddRow(panel, heading, 26);
            var fields = MakeSingleRow(new Padding(0, 3, 0, 0), 4);
            fields.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 201));
            fields.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 111));
            fields.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 172));
            fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            SetupCombo(mode, "Периодичность", new[] { "Только вручную", "Каждый день", "Каждую неделю", "Один раз" });
            SetupCombo(day, "День недели", Array.ConvertAll(Days, d => Russian.DateTimeFormat.GetDayName(d)));
            SetupDatePicker(date, "Дата запуска", "dd.MM.yyyy");
            SetupDatePicker(time, "Время запуска", "HH:mm");
            time.ShowUpDown = true;
            var extra = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
            extra.Controls.Add(date);
            extra.Controls.Add(day);
            fields.Controls.Add(mode, 0, 0);
            fields.Controls.Add(time, 1, 0);
            fields.Controls.Add(extra, 2, 0);
            AddRow(panel, fields, 37);
            AddRow(panel, scheduleNote, 21);
            AddRow(panel, MakeLabel("Расписание работает при закрытом окне, пока вы вошли в Windows.", 9, Muted), 20);
            AddRow(panel, new Panel(), 0);
            return panel;
        }

        private Control LatestRun()
        {
            TableLayoutPanel panel = MakeCard(1);
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            var top = MakeSingleRow(Padding.Empty, 2);
            top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 106));
            top.Controls.Add(reportTitle, 0, 0);
            top.Controls.Add(details, 1, 0);
            details.Visible = false;
            AddRow(panel, top, 30);

            var metrics = MakeSingleRow(new Padding(0, 5, 0, 0), 5);
            for (int i = 0; i < 5; i++) metrics.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 20));
            metrics.Controls.Add(Metric(copied, "Добавлено"), 0, 0);
            metrics.Controls.Add(Metric(updated, "Обновлено"), 1, 0);
            metrics.Controls.Add(Metric(removed, "Удалено"), 2, 0);
            metrics.Controls.Add(Metric(existing, "Уже в копии"), 3, 0);
            metrics.Controls.Add(Metric(errors, "Ошибки"), 4, 0);
            AddRow(panel, metrics, 53);
            var progressLabels = MakeSingleRow(new Padding(0, 3, 0, 0), 2);
            progressLabels.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            progressLabels.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 64));
            progressPercent.TextAlign = ContentAlignment.MiddleRight;
            progressLabels.Controls.Add(progressNote, 0, 0);
            progressLabels.Controls.Add(progressPercent, 1, 0);
            AddRow(panel, progressLabels, 27);
            AddRow(panel, copyProgress, 10);
            AddRow(panel, new Panel(), 0);
            return panel;
        }

        private Control Actions()
        {
            var actions = MakeSingleRow(Padding.Empty, 3);
            actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            actions.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 189));
            actions.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 168));
            save.Margin = new Padding(0, 10, 11, 10);
            run.Margin = new Padding(0, 10, 0, 10);
            runNote.AutoEllipsis = true;
            runNote.Margin = new Padding(0, 0, 12, 0);
            actions.Controls.Add(runNote, 0, 0);
            actions.Controls.Add(save, 1, 0);
            actions.Controls.Add(run, 2, 0);
            return actions;
        }

        private Control Dashboard()
        {
            var panel = MakeTable(Padding.Empty, 1);
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            var folders = MakeSingleRow(Padding.Empty, 2);
            folders.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            folders.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            var sourceCard = DashboardFolder("Источник", savedSource, sourceSize, sourceFiles);
            sourceCard.Margin = new Padding(0, 0, 6, 11);
            var targetCard = DashboardFolder("Резервная копия", savedTarget, targetSize, targetFiles);
            targetCard.Margin = new Padding(6, 0, 0, 11);
            folders.Controls.Add(sourceCard, 0, 0);
            folders.Controls.Add(targetCard, 1, 0);
            AddRow(panel, folders, 155);

            var schedule = MakeCard(1);
            schedule.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            AddRow(schedule, MakeLabel("Последняя успешная синхронизация", 10, Muted), 21);
            AddRow(schedule, lastSync, 30);
            AddRow(schedule, MakeLabel("Сохранённое расписание", 10, Muted), 21);
            AddRow(schedule, savedSchedule, 26);
            AddRow(panel, schedule, 133);

            var copyRules = MakeCard(1);
            copyRules.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            var rulesHeading = MakeSingleRow(Padding.Empty, 2);
            rulesHeading.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            rulesHeading.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 181));
            rulesHeading.Controls.Add(MakeLabel("Правила копирования", 12, Ink, true), 0, 0);
            rulesHeading.Controls.Add(openHistory, 1, 0);
            AddRow(copyRules, rulesHeading, 31);
            AddRow(copyRules, savedRules, 26);
            AddRow(panel, copyRules, 91);

            var config = MakeCard(1);
            config.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            AddRow(config, MakeLabel("Файл настроек", 12, Ink, true), 27);
            StyleInput(configurationLocation, "Путь к файлу настроек");
            configurationLocation.ReadOnly = true;
            AddRow(config, configurationLocation, 28);
            AddRow(config, new Panel(), 0);
            AddRow(panel, config, 94);

            var actions = MakeSingleRow(new Padding(0, 3, 0, 8), 2);
            actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            actions.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 148));
            actions.Controls.Add(refresh, 1, 0);
            AddRow(panel, actions, 47);
            AddRow(panel, new Panel(), 0);
            return panel;
        }

        private static TableLayoutPanel DashboardFolder(string name, Label path, Label size, Label files)
        {
            var card = MakeCard(1);
            card.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            AddRow(card, MakeLabel(name, 12, Ink, true), 26);
            AddRow(card, path, 24);
            AddRow(card, size, 45);
            AddRow(card, files, 22);
            AddRow(card, new Panel(), 0);
            return card;
        }

        private void SelectPage(bool dashboard)
        {
            backupPage.Visible = !dashboard;
            settingsPage.Visible = dashboard;
            backupTab.BackColor = dashboard ? Rail : Accent;
            settingsTab.BackColor = dashboard ? Accent : Rail;
            title.Text = dashboard ? "Сохранённые настройки" : "Резервное копирование";
            ShowJobSubtitle();
            AcceptButton = dashboard ? null : run;
            if (dashboard) RefreshDashboardFromEvent();
            else CancelDashboard();
        }

        private async Task LoadJobs()
        {
            string failure = null;
            try
            {
                List<JobItem> items = await Task.Run(() =>
                {
                    var jobs = new List<JobItem>();
                    foreach (AppState profile in profiles.List())
                    {
                        try
                        {
                            BackupSettings settings = profile.LoadSettings();
                            jobs.Add(new JobItem(profile, ProfileStore.DisplayName(settings)) { Saved = settings, IsSaved = true });
                        }
                        catch (Exception ex)
                        {
                            if (!(ex is IOException || ex is InvalidOperationException || ex is UnauthorizedAccessException)) throw;
                            jobs.Add(new JobItem(profile, "Настройки недоступны") { IsSaved = true, Note = ex.Message, Warning = true });
                        }
                    }
                    return jobs;
                });
                if (IsDisposed) return;
                jobList.Items.AddRange(items.ToArray());
            }
            catch (Exception ex) { failure = "Не удалось прочитать задания: " + ex.Message; }

            if (IsDisposed) return;
            loadingJobs = false;
            if (jobList.Items.Count == 0) AddJob();
            else jobList.SelectedIndex = 0;
            if (failure != null) SetNote(failure, true);
        }

        private void AddJob()
        {
            string name = "Задание " + (jobList.Items.Count + 1).ToString(Russian);
            var item = new JobItem(profiles.NewProfile(), name) { Draft = new BackupSettings { Name = name } };
            jobList.Items.Add(item);
            jobList.SelectedItem = item;
            SelectPage(false);
            jobName.Focus();
            jobName.SelectAll();
        }

        private void ChangeJob(JobItem item)
        {
            if (item == null || item == currentJob) return;
            if (currentJob != null)
            {
                BackupSettings draft = Draft();
                currentJob.Draft = HasEdits(draft) || !currentJob.IsSaved ? draft : null;
                if (!string.IsNullOrWhiteSpace(draft.Name)) currentJob.Name = draft.Name;
            }

            currentJob = item;
            int selection = ++jobSelection;
            folderRequest++;
            CancelDashboard();
            LoadEditorFields(item.Draft ?? saved);
            configurationLocation.Text = item.IsSaved ? Path.Combine(item.State.DirectoryPath, "settings.xml") : "Задание ещё не сохранено";
            DisplayStatus(item);
            RenderNote(item.Note, item.Warning);
            if (settingsPage.Visible) RefreshDashboardFromEvent();
            jobList.Invalidate();
            RefreshStatusFromEvent(item);
            RefreshEditorFromEvent(item, selection);
        }

        private async void RefreshEditorFromEvent(JobItem job, int selection)
        {
            if (!job.IsSaved || job.Busy || job.Draft != null) return;
            int operation = job.Operation;
            try
            {
                BackupSettings settings = await Task.Run(() => job.State.LoadSettings());
                if (IsDisposed || selection != jobSelection || operation != job.Operation || HasEdits(Draft())) return;
                job.Saved = settings;
                job.Name = ProfileStore.DisplayName(settings);
                LoadEditorFields(settings);
                jobList.Invalidate();
            }
            catch (Exception ex)
            {
                if (!IsDisposed && selection == jobSelection && operation == job.Operation)
                    SetJobNote(job, "Не удалось прочитать настройки. " + ex.Message, true);
            }
        }

        private void ShowJobSubtitle()
        {
            subtitle.Text = currentJob == null ? "Загружаю задания…" : "Задание  ·  " + currentJob.Name;
        }

        private void DrawJob(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0) return;
            JobItem item = (JobItem)jobList.Items[e.Index];
            bool selected = (e.State & DrawItemState.Selected) != 0;
            using (var fill = new SolidBrush(selected ? Color.FromArgb(48, 86, 76) : Rail))
                e.Graphics.FillRectangle(fill, Rectangle.Inflate(e.Bounds, 0, -2));
            string label = item.Name + (item.Busy ? "  …" : item.Draft == null ? "" : "  •");
            TextRenderer.DrawText(e.Graphics, label, jobList.Font, Rectangle.Inflate(e.Bounds, -10, 0),
                Color.White, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            if (selected) e.DrawFocusRectangle();
        }

        private async void RefreshDashboardFromEvent() { await RefreshDashboard(); }

        private void CancelDashboard()
        {
            statisticsRequest++;
            if (statisticsCancellation != null)
            {
                statisticsCancellation.Cancel();
                statisticsCancellation = null;
            }
        }

        private async Task RefreshDashboard()
        {
            JobItem job = currentJob;
            if (job == null) return;
            CancelDashboard();
            int request = statisticsRequest;
            var lifetime = new System.Threading.CancellationTokenSource();
            statisticsCancellation = lifetime;
            refresh.Enabled = false;
            openHistory.Enabled = false;
            historyLocation = null;
            savedSource.Text = savedTarget.Text = "Загрузка…";
            lastSync.Text = savedSchedule.Text = savedRules.Text = "—";
            sourceSize.Text = targetSize.Text = "—";
            sourceFiles.Text = targetFiles.Text = "";
            try
            {
                var snapshot = await Task.Run(() =>
                {
                    BackupSettings settings = job.State.LoadSettings();
                    string folder = string.IsNullOrEmpty(settings.Target) ? null : BackupHistory.Location(settings.Target, job.State.ProfileId);
                    return Tuple.Create(settings, folder != null && Directory.Exists(BackupEngine.WindowsPath(folder)) ? folder : null);
                }, lifetime.Token);
                if (IsDisposed || request != statisticsRequest) return;
                BackupSettings profile = snapshot.Item1;
                savedSource.Text = profile.Source ?? "Папка не сохранена";
                savedTarget.Text = profile.Target ?? "Папка не сохранена";
                paths.SetToolTip(savedSource, profile.Source);
                paths.SetToolTip(savedTarget, profile.Target);
                lastSync.Text = profile.LastSyncUtc.HasValue
                    ? profile.LastSyncUtc.Value.ToLocalTime().ToString("dd.MM.yyyy 'в' HH:mm", Russian)
                    : "Ещё не зарегистрирована";
                savedSchedule.Text = ScheduleDescription(profile);
                savedRules.Text = DescribeRules(profile.Rules ?? new BackupRules());
                historyLocation = snapshot.Item2;
                openHistory.Enabled = historyLocation != null;
                string history = string.IsNullOrEmpty(profile.Target) ? null : BackupHistory.Location(profile.Target, job.State.ProfileId);
                sourceSize.Text = string.IsNullOrEmpty(profile.Source) ? "—" : "Считаю…";
                targetSize.Text = string.IsNullOrEmpty(profile.Target) ? "—" : "Считаю…";
                sourceFiles.Text = targetFiles.Text = "";
                var stats = await Task.Run(() => Tuple.Create(
                    BackupEngine.Measure(profile.Source, profile.SourceVolume, cancellation: lifetime.Token),
                    BackupEngine.Measure(profile.Target, profile.TargetVolume, profile.TargetRoot,
                        history == null ? null : Path.GetFileName(history), lifetime.Token)), lifetime.Token);
                if (IsDisposed || request != statisticsRequest) return;
                ShowTotals(profile.Source, stats.Item1, sourceSize, sourceFiles);
                ShowTotals(profile.Target, stats.Item2, targetSize, targetFiles);
            }
            catch (Exception ex)
            {
                if (IsDisposed || request != statisticsRequest) return;
                sourceSize.Text = targetSize.Text = "—";
                sourceFiles.Text = "Ошибка чтения данных: " + ex.Message;
            }
            finally
            {
                if (statisticsCancellation == lifetime) statisticsCancellation = null;
                lifetime.Dispose();
                if (!IsDisposed && request == statisticsRequest) refresh.Enabled = true;
            }
        }

        private static string DescribeRules(BackupRules value)
        {
            var parts = new System.Collections.Generic.List<string>();
            if (value.UpdateChanged || value.KeepVersions) parts.Add("Обновление файлов");
            if (value.DeleteRemoved) parts.Add("Удаление вслед за источником");
            if (value.KeepVersions) parts.Add("Версий на файл: " + value.VersionLimit);
            if (value.VerifyContents) parts.Add("SHA-256");
            return parts.Count == 0 ? "Только добавление новых файлов" : string.Join("  ·  ", parts);
        }

        private void EditRules()
        {
            using (var dialog = new RulesDialog(currentJob.Name, rules))
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                rules = dialog.Result;
                SetNote("Сохраните настройки, чтобы применить правила.", false);
            }
        }

        private void OpenHistory()
        {
            if (historyLocation == null) return;
            try { Process.Start(new ProcessStartInfo { FileName = historyLocation, UseShellExecute = true }); }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "История версий", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }

        private static void ShowTotals(string path, FolderTotals totals, Label size, Label files)
        {
            if (string.IsNullOrEmpty(path)) return;
            if (totals.Errors > 0 && totals.Files == 0)
            {
                size.Text = "—";
                files.Text = "Папка недоступна";
                return;
            }
            string[] units = { "Б", "КБ", "МБ", "ГБ", "ТБ" };
            double bytes = totals.Bytes;
            int index = 0;
            while (bytes >= 1024 && index < units.Length - 1) { bytes /= 1024; index++; }
            size.Text = bytes.ToString(index == 0 ? "N0" : "0.##", Russian) + " " + units[index];
            files.Text = "Файлов: " + totals.Files.ToString("N0", Russian) +
                (totals.Errors > 0 ? " · неполные данные" : "");
        }

        private static string ScheduleDescription(BackupSettings profile)
        {
            string clock = DateTime.Today.AddMinutes(profile.MinuteOfDay).ToString("HH:mm", Russian);
            switch (profile.Mode)
            {
                case ScheduleMode.Daily: return "Каждый день в " + clock;
                case ScheduleMode.Weekly: return Russian.DateTimeFormat.GetDayName(profile.Day) + " в " + clock;
                case ScheduleMode.Once: return profile.Date.ToString("dd.MM.yyyy", Russian) + " в " + clock;
                default: return "Только вручную";
            }
        }

        private static Control Metric(Label value, string caption)
        {
            var metric = MakeTable(Padding.Empty, 1);
            metric.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            AddRow(metric, value, 29);
            AddRow(metric, MakeLabel(caption, 9, Muted), 18);
            return metric;
        }

        private static Control PathRow(TextBox input, Button button, string name)
        {
            var row = MakeSingleRow(Padding.Empty, 2);
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110));
            StyleInput(input, name);
            input.Margin = new Padding(0, 4, 12, 0);
            button.AccessibleName = "Выбрать: " + name;
            button.Margin = new Padding(0, 1, 0, 1);
            row.Controls.Add(input, 0, 0);
            row.Controls.Add(button, 1, 0);
            return row;
        }

        private static void StyleInput(TextBox input, string name)
        {
            input.Dock = DockStyle.Fill;
            input.Margin = Padding.Empty;
            input.Font = new Font("Segoe UI", 11);
            input.BackColor = Input;
            input.ForeColor = Ink;
            input.BorderStyle = BorderStyle.FixedSingle;
            input.AccessibleName = name;
        }

        private static void SetupCombo(ComboBox combo, string name, string[] items)
        {
            combo.Dock = DockStyle.Top;
            combo.Margin = new Padding(0, 0, 12, 0);
            combo.DropDownStyle = ComboBoxStyle.DropDownList;
            combo.FlatStyle = FlatStyle.Flat;
            combo.ForeColor = Ink;
            combo.BackColor = Input;
            combo.AccessibleName = name;
            combo.Items.AddRange(items);
        }

        private static void SetupDatePicker(DateTimePicker picker, string name, string format)
        {
            picker.Dock = DockStyle.Top;
            picker.Margin = new Padding(0, 0, 12, 0);
            picker.AccessibleName = name;
            picker.Format = DateTimePickerFormat.Custom;
            picker.CustomFormat = format;
        }

        private async Task ChooseFolder(TextBox field, string description)
        {
            JobItem job = currentJob;
            int request = ++folderRequest;
            int operation = job.Operation;
            string previous = field.Text;
            bool exists = await Task.Run(() => Directory.Exists(previous));
            if (IsDisposed || request != folderRequest || job.Busy || operation != job.Operation) return;
            using (var dialog = new FolderBrowserDialog { Description = description, ShowNewFolderButton = field == target })
            {
                if (exists) dialog.SelectedPath = previous;
                if (dialog.ShowDialog(this) == DialogResult.OK && request == folderRequest && operation == job.Operation)
                    field.Text = dialog.SelectedPath;
            }
        }

        private void LoadEditorFields(BackupSettings fields)
        {
            loadingFolders = true;
            jobName.Text = fields.Name ?? currentJob.Name;
            rules = fields.Rules ?? new BackupRules();
            source.Text = fields.Source ?? "";
            target.Text = fields.TargetRoot ?? fields.Target ?? "";
            appendSourceName.Checked = fields.TargetRoot != null || fields.Target == null;
            mode.SelectedIndex = (int)fields.Mode;
            day.SelectedIndex = Math.Max(0, Array.IndexOf(Days, fields.Day));
            date.Value = fields.Date;
            time.Value = DateTime.Today.AddMinutes(fields.MinuteOfDay);
            loadingFolders = false;
            ShowJobSubtitle();
            ShowDestination();
            ShowSchedule();
            UpdateInputs();
        }

        private void ShowDestination()
        {
            string from = source.Text.Trim();
            string to = target.Text.Trim();
            if (to.Length == 0 || appendSourceName.Checked && from.Length == 0)
            {
                destination.Text = appendSourceName.Checked ? "Папка копии получит имя источника." : "Выберите папку для копии.";
                paths.SetToolTip(destination, null);
                return;
            }
            try
            {
                destination.Text = "Итоговый путь  ·  " + (appendSourceName.Checked ? BackupEngine.DestinationPath(from, to) : to);
            }
            catch (ArgumentException) { destination.Text = "Проверьте пути к папкам."; }
            paths.SetToolTip(destination, destination.Text);
        }

        private BackupSettings Draft()
        {
            string from = source.Text.Trim();
            string to = target.Text.Trim();
            return new BackupSettings
            {
                Name = jobName.Text.Trim(),
                Rules = rules,
                Source = from,
                Target = appendSourceName.Checked ? null : to,
                TargetRoot = appendSourceName.Checked ? to : null,
                SourceVolume = string.Equals(from.TrimEnd('\\'), (saved.Source ?? "").TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) ? saved.SourceVolume : null,
                TargetVolume = string.Equals(to.TrimEnd('\\'), (saved.TargetRoot ?? saved.Target ?? "").TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) ? saved.TargetVolume : null,
                Mode = (ScheduleMode)mode.SelectedIndex,
                Day = Days[day.SelectedIndex],
                Date = date.Value.Date,
                MinuteOfDay = time.Value.Hour * 60 + time.Value.Minute
            };
        }

        private bool HasEdits(BackupSettings draft)
        {
            return draft.Name != (saved.Name ?? ProfileStore.DisplayName(saved)) ||
                !draft.Rules.SameAs(saved.Rules ?? new BackupRules()) ||
                !PathsMatch(draft.Source, saved.Source) ||
                !PathsMatch(draft.TargetRoot, saved.TargetRoot) ||
                draft.TargetRoot == null && !PathsMatch(draft.Target, saved.Target) ||
                draft.Mode != saved.Mode ||
                draft.Mode != ScheduleMode.Manual && draft.MinuteOfDay != saved.MinuteOfDay ||
                draft.Mode == ScheduleMode.Weekly && draft.Day != saved.Day ||
                draft.Mode == ScheduleMode.Once && draft.Date.Date != saved.Date.Date;
        }

        private static bool PathsMatch(string first, string second)
        {
            return string.Equals((first ?? "").TrimEnd('\\'), (second ?? "").TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
        }

        private async Task CopyNow()
        {
            JobItem job = currentJob;
            if (job == null || job.Busy) return;
            BackupSettings draft = Draft();
            bool needsSave = !job.IsSaved || HasEdits(draft);
            StartOperation(job, "Подготавливаю задание…");
            var throttle = Stopwatch.StartNew();
            int operation = job.Operation;
            var progress = new Progress<BackupProgress>(update =>
            {
                if (job.Busy && operation == job.Operation) UpdateProgress(job, update);
            });
            try
            {
                if (needsSave) await PersistJob(job, draft);
                UpdateProgress(job, new BackupProgress { Scanning = true });
                BackupSettings expected = job.Saved;
                BackupReport result = await Task.Run(() => BackupJob.RunManual(job.State, expected, update =>
                {
                    if (!update.Scanning && update.Percent < 100 && throttle.ElapsedMilliseconds < 120) return;
                    throttle.Restart();
                    ((IProgress<BackupProgress>)progress).Report(update);
                }));
                job.Report = result;
                job.Progress = null;
                SetJobNote(job, ResultMessage(result), result.Errors > 0);
                if (currentJob == job && settingsPage.Visible) RefreshDashboardFromEvent();
            }
            catch (Exception ex) { job.Progress = null; SetJobNote(job, ex.Message, true); }
            finally { FinishOperation(job); }
        }

        private async Task SaveConfiguration()
        {
            JobItem job = currentJob;
            if (job == null || job.Busy) return;
            BackupSettings settings = Draft();
            StartOperation(job, "Сохраняю настройки…");
            try
            {
                await PersistJob(job, settings);
                SetJobNote(job, "Задание сохранено.", false);
            }
            catch (Exception ex) { SetJobNote(job, "Ошибка сохранения. " + ex.Message, true); }
            finally { FinishOperation(job); }
        }

        private async Task PersistJob(JobItem job, BackupSettings settings)
        {
            await saveQueue.WaitAsync();
            try { await Task.Run(() => profiles.Save(job.State, settings, Application.ExecutablePath)); }
            finally { saveQueue.Release(); }
            job.Saved = settings;
            job.IsSaved = true;
            job.Name = settings.Name;
            job.Draft = null;
            if (IsDisposed) return;
            jobList.Invalidate();
            if (currentJob == job)
            {
                LoadEditorFields(settings);
                configurationLocation.Text = Path.Combine(job.State.DirectoryPath, "settings.xml");
                if (settingsPage.Visible) RefreshDashboardFromEvent();
            }
        }

        private async void RefreshStatusFromEvent(JobItem job) { await RefreshStatus(job); }

        private async Task RefreshStatus(JobItem job)
        {
            if (job == null || !job.IsSaved || job.Polling || job.Busy) return;
            job.Polling = true;
            int operation = job.Operation;
            try
            {
                var snapshot = await Task.Run(() => Tuple.Create(job.State.LoadReport(), job.State.LoadProgress()));
                if (IsDisposed || job.Busy || operation != job.Operation) return;
                BackupReport latest = snapshot.Item1;
                bool changed = latest != null && (job.Report == null || latest.FinishedUtc > job.Report.FinishedUtc);
                bool progressChanged = job.Progress != null || snapshot.Item2 != null;
                if (changed) job.Report = latest;
                job.Progress = snapshot.Item2;
                if (currentJob == job)
                {
                    if (changed || progressChanged) DisplayStatus(job);
                    if (changed && settingsPage.Visible) RefreshDashboardFromEvent();
                }
            }
            catch (Exception ex)
            {
                if (!IsDisposed && !job.Busy && operation == job.Operation)
                    SetJobNote(job, "Не удалось прочитать статус. " + ex.Message, true);
            }
            finally { job.Polling = false; }
        }

        private void ShowProgress(BackupProgress progress)
        {
            if (progress.Scanning)
            {
                copyProgress.Style = ProgressBarStyle.Marquee;
                progressNote.Text = "Сканирую файлы…";
                progressPercent.Text = "";
                return;
            }
            copyProgress.Style = ProgressBarStyle.Continuous;
            copyProgress.Value = progress.Percent;
            progressPercent.Text = progress.Percent + " %";
            progressNote.Text = progress.ProcessedFiles.ToString("N0", Russian) + " / " +
                progress.TotalFiles.ToString("N0", Russian) + " файлов" +
                (string.IsNullOrEmpty(progress.File) ? "" : "  ·  " + progress.File);
        }

        private void UpdateProgress(JobItem job, BackupProgress progress)
        {
            job.Progress = progress;
            if (!IsDisposed && currentJob == job) ShowProgress(progress);
        }

        private void DisplayStatus(JobItem job)
        {
            if (job.Report != null) ShowReport(job.Report);
            else
            {
                copied.Text = updated.Text = removed.Text = existing.Text = errors.Text = "—";
                reportTitle.Text = "Последний запуск";
                details.Visible = false;
            }

            if (job.Progress != null) ShowProgress(job.Progress);
            else if (job.Report != null && !job.Busy) EndProgress(job.Report);
            else
            {
                copyProgress.Style = ProgressBarStyle.Continuous;
                copyProgress.Value = 0;
                progressPercent.Text = "—";
                progressNote.Text = "Ожидание запуска";
            }
        }

        private void EndProgress(BackupReport result)
        {
            bool checkedFolders = result != null && (result.FoldersBound || result.Errors == 0);
            copyProgress.Style = ProgressBarStyle.Continuous;
            copyProgress.Value = checkedFolders ? 100 : 0;
            progressPercent.Text = checkedFolders ? "100 %" : "—";
            progressNote.Text = ResultMessage(result);
        }

        private static string ResultMessage(BackupReport result)
        {
            if (result == null || result.Errors > 0) return "Копирование завершилось с ошибками.";
            return result.Copied + result.Updated + result.Deleted == 0 ? "Изменений в копии нет." : "Копирование завершено.";
        }

        private void ShowReport(BackupReport latest)
        {
            reportTitle.Text = "Последний запуск  ·  " + latest.FinishedUtc.ToLocalTime().ToString("dd.MM.yyyy HH:mm", Russian) +
                (latest.Scheduled ? "  ·  по расписанию" : "  ·  вручную");
            copied.Text = latest.Copied.ToString("N0", Russian);
            updated.Text = latest.Updated.ToString("N0", Russian);
            removed.Text = latest.Deleted.ToString("N0", Russian);
            existing.Text = latest.Existing.ToString("N0", Russian);
            errors.Text = latest.Errors.ToString("N0", Russian);
            errors.ForeColor = latest.Errors != 0 ? Warning : Ink;
            details.Visible = latest.Errors > 0 || latest.Links > 0 || latest.DeletionSkipped;
        }

        private void ShowDetails()
        {
            if (report == null) return;
            using (var window = new Form())
            {
                window.Text = "Подробности последнего запуска";
                window.ClientSize = new Size(630, 330);
                window.StartPosition = FormStartPosition.CenterParent;
                window.Padding = new Padding(14);
                window.BackColor = Canvas;
                window.MinimizeBox = false;
                window.ShowInTaskbar = false;
                var text = new TextBox
                {
                    Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill,
                    BackColor = Card, ForeColor = Ink, Font = new Font("Segoe UI", 10),
                    Text = (report.DeletionSkipped ? "Удаление из копии пропущено из-за ошибок при проверке." + Environment.NewLine + Environment.NewLine : "") +
                        (report.Links > 0 ? "Пропущено ссылок и точек подключения: " + report.Links + Environment.NewLine + Environment.NewLine : "") +
                        string.Join(Environment.NewLine + Environment.NewLine, report.Details) +
                        (report.Errors > report.Details.Count ? Environment.NewLine + "Показаны первые " + report.Details.Count + " ошибок." : "")
                };
                window.Controls.Add(text);
                window.KeyPreview = true;
                window.KeyDown += delegate(object sender, KeyEventArgs e) { if (e.KeyCode == Keys.Escape) window.Close(); };
                window.ShowDialog(this);
            }
        }

        private void ShowSchedule()
        {
            if (currentJob == null || loadingFolders) return;
            bool edited = mode.SelectedIndex != (int)saved.Mode;
            if (mode.SelectedIndex > 0)
            {
                edited |= time.Value.Hour * 60 + time.Value.Minute != saved.MinuteOfDay;
                edited |= mode.SelectedIndex == (int)ScheduleMode.Weekly && day.SelectedIndex >= 0 && Days[day.SelectedIndex] != saved.Day;
                edited |= mode.SelectedIndex == (int)ScheduleMode.Once && date.Value.Date != saved.Date.Date;
            }
            if (edited)
            {
                scheduleNote.Text = "Изменения вступят в силу после сохранения.";
                return;
            }
            if (saved.Mode == ScheduleMode.Manual)
            {
                scheduleNote.Text = "Автоматический запуск выключен.";
                return;
            }
            DateTime next = TaskSchedule.NextOccurrence(saved, DateTime.Now);
            scheduleNote.Text = saved.Mode == ScheduleMode.Once && next <= DateTime.Now
                ? "Дата сохранённого запуска прошла."
                : "Сохранённое расписание  ·  ближайшая дата " + next.ToString("dd.MM.yyyy 'в' HH:mm", Russian);
        }

        private void StartOperation(JobItem job, string message)
        {
            job.Operation++;
            job.Busy = true;
            job.Progress = null;
            activeOperations++;
            UpdateInputs();
            SetJobNote(job, message, false);
            jobList.Invalidate();
        }

        private void FinishOperation(JobItem job)
        {
            job.Busy = false;
            activeOperations--;
            if (IsDisposed) return;
            if (currentJob == job)
            {
                DisplayStatus(job);
                UpdateInputs();
            }
            jobList.Invalidate();
        }

        private void SetNote(string message, bool warning)
        {
            if (currentJob != null) SetJobNote(currentJob, message, warning);
            else RenderNote(message, warning);
        }

        private void SetJobNote(JobItem job, string message, bool warning)
        {
            job.Note = message;
            job.Warning = warning;
            if (!IsDisposed && currentJob == job) RenderNote(message, warning);
        }

        private void RenderNote(string message, bool warning)
        {
            runNote.Text = message;
            runNote.ForeColor = warning ? Warning : Muted;
            runNote.AccessibleDescription = message;
            paths.SetToolTip(runNote, message);
        }

        private void UpdateInputs()
        {
            bool editable = currentJob != null && !currentJob.Busy;
            jobList.Enabled = addJob.Enabled = !loadingJobs;
            jobName.Enabled = editRules.Enabled = appendSourceName.Enabled = editable;
            source.Enabled = target.Enabled = sourcePicker.Enabled = targetPicker.Enabled = editable;
            mode.Enabled = run.Enabled = save.Enabled = editable;
            time.Enabled = editable && mode.SelectedIndex > 0;
            day.Visible = mode.SelectedIndex == (int)ScheduleMode.Weekly;
            date.Visible = mode.SelectedIndex == (int)ScheduleMode.Once;
            day.Enabled = date.Enabled = editable;
        }

        private static TableLayoutPanel MakeCard(int columns)
        {
            var panel = MakeTable(new Padding(16, 9, 16, 10), columns);
            panel.Margin = new Padding(0, 0, 0, 11);
            panel.BackColor = Card;
            return panel;
        }

        private static TableLayoutPanel MakeTable(Padding padding, int columns)
        {
            return new TableLayoutPanel { ColumnCount = columns, Dock = DockStyle.Fill, Padding = padding, Margin = Padding.Empty };
        }

        private static TableLayoutPanel MakeSingleRow(Padding padding, int columns)
        {
            TableLayoutPanel table = MakeTable(padding, columns);
            table.RowCount = 1;
            table.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            return table;
        }

        private static void AddRow(TableLayoutPanel table, Control control, int height)
        {
            int row = table.RowCount++;
            table.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
            table.Controls.Add(control, 0, row);
        }

        private static Label MakeLabel(string text, float size, Color foreground, bool bold = false)
        {
            return new Label { Text = text, Dock = DockStyle.Fill, Margin = Padding.Empty, AutoEllipsis = true,
                TextAlign = ContentAlignment.MiddleLeft, ForeColor = foreground,
                Font = new Font("Segoe UI", size, bold ? FontStyle.Bold : FontStyle.Regular) };
        }

        private static Button MakeButton(string text, int width, bool primary)
        {
            var button = new Button { Text = text, Width = width, Dock = DockStyle.Fill, Margin = Padding.Empty, FlatStyle = FlatStyle.Flat,
                BackColor = primary ? Accent : Input, ForeColor = primary ? Canvas : Ink, UseVisualStyleBackColor = false,
                Font = new Font("Segoe UI", 9, primary ? FontStyle.Bold : FontStyle.Regular) };
            button.FlatAppearance.BorderSize = 0;
            button.FlatAppearance.MouseOverBackColor = primary ? Color.FromArgb(18, 132, 98) : Color.FromArgb(220, 236, 229);
            button.FlatAppearance.MouseDownBackColor = primary ? Color.FromArgb(10, 87, 67) : Color.FromArgb(208, 227, 219);
            return button;
        }
    }
}
