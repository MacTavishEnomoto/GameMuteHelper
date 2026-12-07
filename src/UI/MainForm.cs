using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;
using GameMuteHelper.Core;
using GameMuteHelper.Models;
using GameMuteHelper.Storage;
using GameMuteHelper.UI.Controls;
using GameMuteHelper.Win32;

namespace GameMuteHelper.UI
{
    // 轻量化响应式主窗体：
    // - 不直接操作 COM 音频或枚举系统进程，所有核心逻辑完全由独立 MTA 线程 MonitorEngine 负责；
    // - 通过 WindowFocusWatcher 监听 Win32 前台/最小化/还原事件并零延迟转发给引擎；
    // - 仅根据引擎发布的不可变 EngineSnapshot 刷新卡片、徽章与托盘。
    internal class MainForm : Form
    {
        private readonly EventWaitHandle _showEvent;
        private readonly bool _isAdmin;
        private readonly string _selfProcName;
        private readonly MonitorEngine _engine;
        private readonly WindowFocusWatcher _focusWatcher;

        private readonly Dictionary<string, Image> _iconCache = new Dictionary<string, Image>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _iconLoading = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly object _iconCacheSync = new object();
        private readonly List<AppCardControl> _visibleCards = new List<AppCardControl>();

        private EngineSnapshot _snapshot;
        private bool _exiting;
        private bool _autostartUpdating;
        private string _lastTrayKey = "";
        private string _lastSearchQuery = "";
        private string _lastRuleSignature = "";
        private int _lastViewIndex = -1;
        private int _uiSyncPending;

        private ToolTip _tips;
        private SegmentedTabs _tabs;
        private SearchInput _searchInput;
        private PillButton _addExeBtn;
        private PillButton _pauseBtn;
        private PillButton _refreshBtn;
        private PillButton _debounceBtn;
        private PillButton _fadeBtn;
        private PillButton _hideBtn;
        private ToggleSwitch _autostartToggle;
        private Label _statusBadge;
        private Label _footerStatus;
        private Panel _cardsHost;
        private Label _emptyLabel;
        private ContextMenuStrip _debounceMenu;
        private ContextMenuStrip _fadeMenu;

        private NotifyIcon _tray;
        private ToolStripMenuItem _miPause;
        private Icon _iconActive;
        private Icon _iconMuted;
        private Icon _iconPaused;
        private System.Windows.Forms.Timer _uiHeartbeatTimer;
        private IMessageFilter _wheelFilter;

        public MainForm(EventWaitHandle showEvent, bool startBackground, bool isAdmin)
        {
            _showEvent = showEvent;
            _isAdmin = isAdmin;
            using (Process cur = Process.GetCurrentProcess()) _selfProcName = cur.ProcessName;

            _engine = new MonitorEngine(_selfProcName);
            _snapshot = _engine.LatestSnapshot;

            Theme.InitScale(this);
            BuildIcons();
            BuildUI();
            BuildTray();

            _engine.SnapshotUpdated += OnEngineSnapshot;
            _engine.StatusMessage += OnEngineStatusMessage;

            _focusWatcher = new WindowFocusWatcher();
            _focusWatcher.FocusActivity += _engine.NotifyFocusActivity;

            SystemEvents.SessionEnding += OnSessionEnding;

            RebuildCardList();
            UpdateHeaderAndTray();

            _engine.Start();

            // 仅负责单实例唤醒信号与托盘状态同步（极轻量，不做任何重 I/O）
            _uiHeartbeatTimer = new System.Windows.Forms.Timer();
            _uiHeartbeatTimer.Interval = 250;
            _uiHeartbeatTimer.Tick += OnUiHeartbeat;
            _uiHeartbeatTimer.Start();

            _wheelFilter = new WheelScrollFilter(this, _cardsHost);
            Application.AddMessageFilter(_wheelFilter);

            if (startBackground)
            {
                ShowInTaskbar = false;
            }
        }

        private void BuildIcons()
        {
            _iconActive = Theme.CreateAppIcon(Theme.Accent, false);
            _iconMuted = Theme.CreateAppIcon(Theme.Amber, true);
            _iconPaused = Theme.CreateAppIcon(Theme.TextMuted, true);
        }

        private void BuildUI()
        {
            _tips = new ToolTip();

            Text = "GameMuteHelper";
            Icon = _iconActive;
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            Font = Theme.FontBody;
            AutoScaleMode = AutoScaleMode.None;
            ClientSize = new Size(Theme.S(880), Theme.S(580));
            MinimumSize = new Size(Theme.S(760), Theme.S(460));
            StartPosition = FormStartPosition.CenterScreen;
            DoubleBuffered = true;

            HandleCreated += (s, e) => NativeMethods.ApplyWindowLightTheme(Handle);
            Shown += (s, e) => { ActiveControl = null; };
            FormClosing += (s, e) =>
            {
                if (!_exiting)
                {
                    e.Cancel = true;
                    Hide();
                }
            };

            int w = ClientSize.Width;

            // --- 1. Flat Minimalist Header ---
            Panel header = new Panel();
            header.Size = new Size(w, Theme.S(60));
            header.Dock = DockStyle.Top;
            header.BackColor = Theme.Surface;
            header.Paint += (s, e) =>
            {
                using (Pen p = new Pen(Theme.Border, 1f))
                    e.Graphics.DrawLine(p, 0, header.Height - 1, header.Width, header.Height - 1);
            };

            Label brand = new Label();
            brand.Text = "GameMuteHelper";
            brand.Font = Theme.FontBrand;
            brand.ForeColor = Theme.Text;
            brand.AutoSize = true;
            brand.Location = new Point(Theme.S(20), Theme.S(11));
            header.Controls.Add(brand);

            _statusBadge = new Label();
            _statusBadge.Font = Theme.FontSmall;
            _statusBadge.ForeColor = Theme.Green;
            _statusBadge.AutoSize = true;
            _statusBadge.Location = new Point(Theme.S(21), Theme.S(35));
            header.Controls.Add(_statusBadge);

            int btnY = Theme.S(15);
            _pauseBtn = new PillButton();
            _pauseBtn.Text = "暂停";
            _pauseBtn.Style = PillStyle.Subtle;
            _pauseBtn.CornerRadius = 6;
            _pauseBtn.Size = new Size(Theme.S(68), Theme.S(30));
            _pauseBtn.Location = new Point(w - Theme.S(88), btnY);
            _pauseBtn.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _pauseBtn.Click += (s, e) => TogglePaused();
            header.Controls.Add(_pauseBtn);

            _addExeBtn = new PillButton();
            _addExeBtn.Text = "+ 添加";
            _addExeBtn.Style = PillStyle.Accent;
            _addExeBtn.CornerRadius = 6;
            _addExeBtn.Size = new Size(Theme.S(76), Theme.S(30));
            _addExeBtn.Location = new Point(w - Theme.S(172), btnY);
            _addExeBtn.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _addExeBtn.Click += OnAddExeClicked;
            _tips.SetToolTip(_addExeBtn, "手动选择 .exe 程序加入接管列表");
            header.Controls.Add(_addExeBtn);

            _tabs = new SegmentedTabs();
            _tabs.Size = new Size(Theme.S(204), Theme.S(30));
            _tabs.Location = new Point(w - Theme.S(386), btnY);
            _tabs.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _tabs.SelectedIndexChanged += (s, e) =>
            {
                if (_tabs.SelectedIndex == 1) _engine.RequestRunningScan();
                _refreshBtn.Visible = (_tabs.SelectedIndex == 1);
                RebuildCardList();
            };
            header.Controls.Add(_tabs);

            // --- 2. Compact Search & Action Strip ---
            Panel toolbar = new Panel();
            toolbar.Size = new Size(w, Theme.S(48));
            toolbar.Dock = DockStyle.Top;
            toolbar.BackColor = Theme.Bg;

            _searchInput = new SearchInput();
            _searchInput.Location = new Point(Theme.S(20), Theme.S(10));
            _searchInput.Size = new Size(Theme.S(320), Theme.S(30));
            _searchInput.QueryChanged += (s, e) => RebuildCardList();
            toolbar.Controls.Add(_searchInput);

            _refreshBtn = new PillButton();
            _refreshBtn.Text = "刷新列表";
            _refreshBtn.Style = PillStyle.Subtle;
            _refreshBtn.CornerRadius = 6;
            _refreshBtn.Font = Theme.FontSmall;
            _refreshBtn.Size = new Size(Theme.S(78), Theme.S(30));
            _refreshBtn.Location = new Point(Theme.S(348), Theme.S(10));
            _refreshBtn.Visible = false;
            _refreshBtn.Click += (s, e) =>
            {
                _engine.RequestRunningScan();
                SetFooterMessage("正在刷新运行中的程序列表...");
            };
            toolbar.Controls.Add(_refreshBtn);

            Label colHint = new Label();
            colHint.Text = "后台音量  ·  智能让路";
            colHint.Font = Theme.FontSmall;
            colHint.ForeColor = Theme.TextDim;
            colHint.AutoSize = true;
            colHint.Location = new Point(w - Theme.S(160), Theme.S(18));
            colHint.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            toolbar.Controls.Add(colHint);
            _tabs.SelectedIndexChanged += (s, e) => { colHint.Visible = (_tabs.SelectedIndex == 0); };

            // --- 3. Flat Minimalist Footer ---
            Panel footer = new Panel();
            footer.Size = new Size(w, Theme.S(46));
            footer.Dock = DockStyle.Bottom;
            footer.BackColor = Theme.Surface;
            footer.Paint += (s, e) =>
            {
                using (Pen p = new Pen(Theme.Border, 1f))
                    e.Graphics.DrawLine(p, 0, 0, footer.Width, 0);
            };

            _autostartToggle = new ToggleSwitch();
            _autostartToggle.Location = new Point(Theme.S(20), (footer.Height - _autostartToggle.Height) / 2);
            AutostartManager.SyncPathIfEnabled(_isAdmin);
            _autostartToggle.Checked = AutostartManager.IsEnabled();
            _autostartToggle.CheckedChanged += (s, e) =>
            {
                if (_autostartUpdating) return;
                bool want = _autostartToggle.Checked;
                bool ok = AutostartManager.SetEnabled(want, _isAdmin);
                if (!ok)
                {
                    _autostartUpdating = true;
                    _autostartToggle.Checked = !want;
                    _autostartUpdating = false;
                }
                SetFooterMessage(ok
                    ? (want ? "已开启开机自启（后台托盘）" : "已关闭开机自启")
                    : "设置开机自启失败，请检查管理员权限");
            };
            footer.Controls.Add(_autostartToggle);

            Label autoLbl = new Label();
            autoLbl.Text = "开机自启";
            autoLbl.Font = Theme.FontSmall;
            autoLbl.ForeColor = Theme.TextMuted;
            autoLbl.AutoSize = true;
            autoLbl.Location = new Point(Theme.S(60), Theme.S(15));
            footer.Controls.Add(autoLbl);

            _debounceMenu = BuildPresetMenu(new int[] { 0, 300, 500, 1000, 2000, 3000 }, "0 ms (立即触发)", delegate(int val)
            {
                _engine.SetDebounceMs(val);
                _debounceBtn.Text = string.Format("防抖 {0}ms ▾", val);
            });

            _debounceBtn = new PillButton();
            _debounceBtn.Text = string.Format("防抖 {0}ms ▾", _snapshot.DebounceMs);
            _debounceBtn.Style = PillStyle.Subtle;
            _debounceBtn.Font = Theme.FontSmall;
            _debounceBtn.CornerRadius = 6;
            _debounceBtn.Size = new Size(Theme.S(96), Theme.S(26));
            _debounceBtn.Location = new Point(Theme.S(126), (footer.Height - _debounceBtn.Height) / 2);
            _debounceBtn.Click += (s, e) => _debounceMenu.Show(_debounceBtn, new Point(0, -_debounceMenu.PreferredSize.Height));
            footer.Controls.Add(_debounceBtn);

            _fadeMenu = BuildPresetMenu(new int[] { 0, 200, 500, 1000, 2000, 3000 }, "0 ms (瞬间切换)", delegate(int val)
            {
                _engine.SetFadeMs(val);
                _fadeBtn.Text = string.Format("渐变 {0}ms ▾", val);
            });

            _fadeBtn = new PillButton();
            _fadeBtn.Text = string.Format("渐变 {0}ms ▾", _snapshot.FadeMs);
            _fadeBtn.Style = PillStyle.Subtle;
            _fadeBtn.Font = Theme.FontSmall;
            _fadeBtn.CornerRadius = 6;
            _fadeBtn.Size = new Size(Theme.S(96), Theme.S(26));
            _fadeBtn.Location = new Point(Theme.S(230), (footer.Height - _fadeBtn.Height) / 2);
            _fadeBtn.Click += (s, e) => _fadeMenu.Show(_fadeBtn, new Point(0, -_fadeMenu.PreferredSize.Height));
            _tips.SetToolTip(_fadeBtn, "切后台降音量 / 切前台恢复音量的线性过渡时长");
            footer.Controls.Add(_fadeBtn);

            PillButton logBtn = new PillButton();
            logBtn.Text = "数据目录";
            logBtn.Style = PillStyle.Ghost;
            logBtn.CornerRadius = 6;
            logBtn.Font = Theme.FontSmall;
            logBtn.Size = new Size(Theme.S(70), Theme.S(26));
            logBtn.Location = new Point(Theme.S(334), (footer.Height - logBtn.Height) / 2);
            logBtn.Click += (s, e) => { try { Process.Start("explorer.exe", AppLogger.DataDir); } catch { } };
            footer.Controls.Add(logBtn);

            _hideBtn = new PillButton();
            _hideBtn.Text = "收起托盘";
            _hideBtn.Style = PillStyle.Subtle;
            _hideBtn.CornerRadius = 6;
            _hideBtn.Font = Theme.FontSmall;
            _hideBtn.Size = new Size(Theme.S(78), Theme.S(26));
            _hideBtn.Location = new Point(w - Theme.S(98), (footer.Height - _hideBtn.Height) / 2);
            _hideBtn.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _hideBtn.Click += (s, e) => Hide();
            footer.Controls.Add(_hideBtn);

            _footerStatus = new Label();
            _footerStatus.Font = Theme.FontSmall;
            _footerStatus.ForeColor = Theme.TextDim;
            _footerStatus.AutoEllipsis = true;
            _footerStatus.TextAlign = ContentAlignment.MiddleRight;
            _footerStatus.Location = new Point(Theme.S(414), Theme.S(13));
            _footerStatus.Size = new Size(Math.Max(Theme.S(80), w - Theme.S(522)), Theme.S(20));
            _footerStatus.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top;
            _footerStatus.Text = "更改将自动保存并即时生效";
            footer.Controls.Add(_footerStatus);

            // --- 4. Scrollable Card Host ---
            _cardsHost = new Panel();
            _cardsHost.Dock = DockStyle.Fill;
            _cardsHost.AutoScroll = true;
            _cardsHost.BackColor = Theme.Bg;
            _cardsHost.Padding = new Padding(Theme.S(20), Theme.S(4), Theme.S(20), Theme.S(14));
            _cardsHost.Resize += (s, e) => ResizeCards();

            _emptyLabel = new Label();
            _emptyLabel.Font = Theme.FontBody;
            _emptyLabel.ForeColor = Theme.TextMuted;
            _emptyLabel.TextAlign = ContentAlignment.MiddleCenter;
            _emptyLabel.Dock = DockStyle.Fill;
            _emptyLabel.Visible = false;
            _cardsHost.Controls.Add(_emptyLabel);

            Controls.Add(_cardsHost);
            Controls.Add(toolbar);
            Controls.Add(header);
            Controls.Add(footer);
        }

        private static ContextMenuStrip BuildPresetMenu(int[] presets, string zeroLabel, Action<int> onPick)
        {
            ContextMenuStrip menu = new ContextMenuStrip();
            menu.Renderer = new LightMenuRenderer();
            menu.BackColor = Theme.Surface;
            menu.ForeColor = Theme.Text;
            menu.Font = Theme.FontSmall;
            menu.ShowImageMargin = false;
            for (int i = 0; i < presets.Length; i++)
            {
                int val = presets[i];
                ToolStripMenuItem item = new ToolStripMenuItem(val == 0 ? zeroLabel : (val + " ms"));
                item.Click += (s, e) => onPick(val);
                menu.Items.Add(item);
            }
            return menu;
        }

        private void BuildTray()
        {
            _tray = new NotifyIcon();
            _tray.Icon = _iconActive;
            _tray.Text = "GameMuteHelper";
            _tray.Visible = true;
            _tray.DoubleClick += (s, e) => ShowMainWindow();

            ContextMenuStrip menu = new ContextMenuStrip();
            menu.Renderer = new LightMenuRenderer();
            menu.BackColor = Theme.Surface;
            menu.ForeColor = Theme.Text;
            menu.Font = Theme.FontBody;
            menu.ShowImageMargin = false;

            ToolStripMenuItem miOpen = new ToolStripMenuItem("打开主界面");
            miOpen.Click += (s, e) => ShowMainWindow();
            menu.Items.Add(miOpen);

            _miPause = new ToolStripMenuItem("暂停监控");
            _miPause.Click += (s, e) => TogglePaused();
            menu.Items.Add(_miPause);

            ToolStripMenuItem miData = new ToolStripMenuItem("打开配置与日志目录");
            miData.Click += (s, e) => { try { Process.Start("explorer.exe", AppLogger.DataDir); } catch { } };
            menu.Items.Add(miData);

            menu.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem miExit = new ToolStripMenuItem("退出程序");
            miExit.Click += (s, e) => ExitApplication();
            menu.Items.Add(miExit);

            _tray.ContextMenuStrip = menu;
        }

        // --- 来自引擎线程的回调（合并节流后安全切回 UI 线程） ---

        private void OnEngineSnapshot(EngineSnapshot snap)
        {
            if (_exiting || IsDisposed || !IsHandleCreated) return;
            if (Interlocked.Exchange(ref _uiSyncPending, 1) != 0) return;
            try
            {
                BeginInvoke((Action)delegate
                {
                    Interlocked.Exchange(ref _uiSyncPending, 0);
                    if (_exiting || IsDisposed) return;
                    ApplySnapshotToUi(_engine.LatestSnapshot);
                });
            }
            catch
            {
                Interlocked.Exchange(ref _uiSyncPending, 0);
            }
        }

        private void OnEngineStatusMessage(string msg)
        {
            if (_exiting || IsDisposed || !IsHandleCreated) return;
            try
            {
                BeginInvoke((Action)delegate { SetFooterMessage(msg); });
            }
            catch { }
        }

        private void OnUiHeartbeat(object sender, EventArgs e)
        {
            if (_exiting) return;
            try
            {
                if (_showEvent.WaitOne(0)) ShowMainWindow();
                EngineSnapshot latest = _engine.LatestSnapshot;
                if (latest != null && !ReferenceEquals(latest, _snapshot))
                {
                    ApplySnapshotToUi(latest);
                }
            }
            catch (Exception ex)
            {
                AppLogger.Log("UI heartbeat error: " + ex.Message, "ERROR");
            }
        }

        private void ApplySnapshotToUi(EngineSnapshot snap)
        {
            if (snap == null) return;
            _snapshot = snap;
            UpdateHeaderAndTray();
            ScheduleMissingIcons(snap);

            if (!Visible) return;

            _tabs.SetLabels(string.Format("已接管 ({0})", snap.RuleCount), "运行中");
            string sig = ComputeRuleSignature(snap.Rules);
            bool rulesChanged = !string.Equals(sig, _lastRuleSignature, StringComparison.Ordinal);

            if (_tabs.SelectedIndex == 0)
            {
                if (rulesChanged)
                {
                    RebuildCardList();
                }
                else
                {
                    for (int i = 0; i < _visibleCards.Count; i++)
                    {
                        AppCardControl card = _visibleCards[i];
                        RunningAppInfo info;
                        if (snap.RunningApps.TryGetValue(card.ProcessName, out info))
                            card.UpdateTitle(info.WindowTitle);
                        Image ico = GetCachedIcon(card.ProcessName);
                        if (ico != null) card.UpdateIcon(ico);
                        ApplyCardBadge(card);
                    }
                }
            }
            else
            {
                if (rulesChanged || !TrySoftRefreshRunningCards())
                {
                    RebuildCardList();
                }
            }
        }

        private static string ComputeRuleSignature(Dictionary<string, AppRule> rules)
        {
            if (rules == null || rules.Count == 0) return "";
            List<string> keys = rules.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToList();
            return string.Join("|", keys.ToArray());
        }

        // 仅在后台提取缺失的 EXE 文件图标（纯磁盘读取，绝不碰 Core Audio COM）
        private void ScheduleMissingIcons(EngineSnapshot snap)
        {
            if (snap == null || snap.RunningApps == null) return;
            List<KeyValuePair<string, string>> toLoad = null;
            lock (_iconCacheSync)
            {
                foreach (KeyValuePair<string, RunningAppInfo> kv in snap.RunningApps)
                {
                    if (string.IsNullOrEmpty(kv.Value.ExePath)) continue;
                    if (_iconCache.ContainsKey(kv.Key) || _iconLoading.Contains(kv.Key)) continue;
                    _iconLoading.Add(kv.Key);
                    if (toLoad == null) toLoad = new List<KeyValuePair<string, string>>();
                    toLoad.Add(new KeyValuePair<string, string>(kv.Key, kv.Value.ExePath));
                }
            }
            if (toLoad == null) return;

            ThreadPool.QueueUserWorkItem(delegate
            {
                Dictionary<string, Image> loaded = new Dictionary<string, Image>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < toLoad.Count; i++)
                {
                    string name = toLoad[i].Key;
                    string path = toLoad[i].Value;
                    try
                    {
                        if (File.Exists(path))
                        {
                            using (Icon ico = Icon.ExtractAssociatedIcon(path))
                            {
                                if (ico != null) loaded[name] = ico.ToBitmap();
                            }
                        }
                    }
                    catch { }
                }

                lock (_iconCacheSync)
                {
                    for (int i = 0; i < toLoad.Count; i++) _iconLoading.Remove(toLoad[i].Key);
                    foreach (KeyValuePair<string, Image> kv in loaded)
                    {
                        if (!_iconCache.ContainsKey(kv.Key)) _iconCache[kv.Key] = kv.Value;
                        else kv.Value.Dispose();
                    }
                }

                if (loaded.Count > 0 && !_exiting && !IsDisposed && IsHandleCreated)
                {
                    try
                    {
                        BeginInvoke((Action)delegate
                        {
                            if (_exiting || IsDisposed || !Visible) return;
                            for (int i = 0; i < _visibleCards.Count; i++)
                            {
                                Image ico = GetCachedIcon(_visibleCards[i].ProcessName);
                                if (ico != null) _visibleCards[i].UpdateIcon(ico);
                            }
                        });
                    }
                    catch { }
                }
            });
        }

        private Image GetCachedIcon(string procName)
        {
            lock (_iconCacheSync)
            {
                Image ico;
                return _iconCache.TryGetValue(procName, out ico) ? ico : null;
            }
        }

        private void RebuildCardList()
        {
            EngineSnapshot snap = _snapshot ?? _engine.LatestSnapshot;
            if (snap == null) return;

            _tabs.SetLabels(string.Format("已接管 ({0})", snap.RuleCount), "运行中");
            string q = _searchInput.Query.ToLowerInvariant();
            bool managedTab = (_tabs.SelectedIndex == 0);
            bool resetScroll = (_lastViewIndex != _tabs.SelectedIndex) || !string.Equals(_lastSearchQuery, q, StringComparison.Ordinal);

            if (!managedTab && string.IsNullOrEmpty(q) && TrySoftRefreshRunningCards())
            {
                _lastViewIndex = _tabs.SelectedIndex;
                _lastSearchQuery = q;
                return;
            }

            int savedScrollY = resetScroll ? 0 : Math.Max(0, -_cardsHost.AutoScrollPosition.Y);
            _lastViewIndex = _tabs.SelectedIndex;
            _lastSearchQuery = q;
            _lastRuleSignature = ComputeRuleSignature(snap.Rules);

            _cardsHost.SuspendLayout();
            _cardsHost.AutoScrollPosition = new Point(0, 0);
            for (int i = 0; i < _visibleCards.Count; i++)
            {
                _cardsHost.Controls.Remove(_visibleCards[i]);
                _visibleCards[i].Dispose();
            }
            _visibleCards.Clear();

            List<string> names = managedTab
                ? snap.Rules.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToList()
                : snap.RunningApps.Keys
                    .OrderBy(k => snap.Rules.ContainsKey(k) ? 1 : 0)
                    .ThenBy(k => k, StringComparer.OrdinalIgnoreCase)
                    .ToList();

            int padX = Theme.S(20);
            int y = Theme.S(2);
            int cardW = Math.Max(Theme.S(300), _cardsHost.ClientSize.Width - padX * 2);

            for (int i = 0; i < names.Count; i++)
            {
                string name = names[i];
                RunningAppInfo runInfo;
                string title = snap.RunningApps.TryGetValue(name, out runInfo) ? (runInfo.WindowTitle ?? "") : "";
                if (!string.IsNullOrEmpty(q))
                {
                    if (!name.ToLowerInvariant().Contains(q) && !title.ToLowerInvariant().Contains(q)) continue;
                }

                AppRule rule;
                snap.Rules.TryGetValue(name, out rule);
                AppCardControl card = new AppCardControl(name, title, GetCachedIcon(name), managedTab, rule, rule != null, _tips);
                card.Location = new Point(padX, y);
                card.Width = cardW;

                if (managedTab)
                {
                    card.LimitRuleChanged += _engine.UpdateLimitRule;
                    card.AudioRuleChanged += _engine.UpdateAudioRule;
                    card.RemoveClicked += OnRemoveRule;
                }
                else
                {
                    card.AddClicked += OnAddRunningApp;
                }

                ApplyCardBadge(card);
                _cardsHost.Controls.Add(card);
                _visibleCards.Add(card);
                y += card.Height + Theme.S(6);
            }

            if (_visibleCards.Count == 0)
            {
                _emptyLabel.Text = managedTab
                    ? (string.IsNullOrEmpty(q) ? "尚未接管任何应用\r\n切换到「运行中」一键添加，或点击右上角「+ 添加」" : "未找到匹配的已接管应用")
                    : "未找到匹配的运行中应用";
                _emptyLabel.Visible = true;
            }
            else
            {
                _emptyLabel.Visible = false;
            }

            _cardsHost.ResumeLayout(true);
            ResizeCards();
            if (savedScrollY > 0 && _cardsHost.VerticalScroll.Visible)
            {
                int maxDown = Math.Max(0, _cardsHost.VerticalScroll.Maximum - _cardsHost.VerticalScroll.LargeChange + 1);
                _cardsHost.AutoScrollPosition = new Point(0, Math.Min(savedScrollY, maxDown));
            }
        }

        private bool TrySoftRefreshRunningCards()
        {
            EngineSnapshot snap = _snapshot;
            if (snap == null || _visibleCards.Count == 0) return false;
            for (int i = 0; i < _visibleCards.Count; i++)
            {
                AppCardControl card = _visibleCards[i];
                if (card.IsManagedView) return false;
                if (card.IsAlreadyManaged != snap.Rules.ContainsKey(card.ProcessName)) return false;
            }

            if (_visibleCards.Count != snap.RunningApps.Count) return false;
            HashSet<string> current = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < _visibleCards.Count; i++) current.Add(_visibleCards[i].ProcessName);
            if (current.Count != snap.RunningApps.Count) return false;
            foreach (string k in snap.RunningApps.Keys)
            {
                if (!current.Contains(k)) return false;
            }

            for (int i = 0; i < _visibleCards.Count; i++)
            {
                AppCardControl card = _visibleCards[i];
                RunningAppInfo info;
                if (snap.RunningApps.TryGetValue(card.ProcessName, out info))
                    card.UpdateTitle(info.WindowTitle ?? "");
                Image ico = GetCachedIcon(card.ProcessName);
                if (ico != null) card.UpdateIcon(ico);
                ApplyCardBadge(card);
            }
            return true;
        }

        private void ResizeCards()
        {
            int padX = Theme.S(20);
            int w = Math.Max(Theme.S(300), _cardsHost.ClientSize.Width - padX * 2);
            for (int i = 0; i < _visibleCards.Count; i++) _visibleCards[i].Width = w;
        }

        private void ApplyCardBadge(AppCardControl card)
        {
            EngineSnapshot snap = _snapshot;
            if (snap == null) return;
            if (snap.IsPaused && card.IsManagedView)
            {
                card.SetBadge(new AppStatusBadge("已暂停", AppStatusTone.Neutral));
                return;
            }
            AppStatusBadge badge;
            if (snap.Badges.TryGetValue(card.ProcessName, out badge))
            {
                card.SetBadge(badge);
                return;
            }
            bool running = snap.LiveProcessNames.Contains(card.ProcessName) || snap.RunningApps.ContainsKey(card.ProcessName);
            card.SetBadge(running
                ? new AppStatusBadge("运行中", AppStatusTone.Active)
                : new AppStatusBadge("未运行", AppStatusTone.Neutral));
        }

        private void OnRemoveRule(string procName)
        {
            _engine.RemoveRule(procName);
        }

        private void OnAddRunningApp(string procName)
        {
            _engine.AddRule(procName);
        }

        private void OnAddExeClicked(object sender, EventArgs e)
        {
            using (OpenFileDialog dlg = new OpenFileDialog())
            {
                dlg.Title = "选择要接管的游戏或程序 (.exe)";
                dlg.Filter = "可执行文件 (*.exe)|*.exe";
                dlg.Multiselect = true;
                if (dlg.ShowDialog(this) != DialogResult.OK) return;

                List<string> toAdd = new List<string>();
                for (int i = 0; i < dlg.FileNames.Length; i++)
                {
                    string fp = dlg.FileNames[i];
                    string pn = Path.GetFileNameWithoutExtension(fp);
                    if (string.IsNullOrEmpty(pn) || pn.Equals(_selfProcName, StringComparison.OrdinalIgnoreCase)) continue;
                    toAdd.Add(pn);
                    lock (_iconCacheSync)
                    {
                        if (!_iconCache.ContainsKey(pn))
                        {
                            try
                            {
                                using (Icon ico = Icon.ExtractAssociatedIcon(fp))
                                {
                                    if (ico != null) _iconCache[pn] = ico.ToBitmap();
                                }
                            }
                            catch { }
                        }
                    }
                }
                if (toAdd.Count > 0)
                {
                    _tabs.SelectedIndex = 0;
                    _engine.AddRules(toAdd);
                }
            }
        }

        private void TogglePaused()
        {
            bool paused = _snapshot != null && _snapshot.IsPaused;
            _engine.SetPaused(!paused);
        }

        private void SetFooterMessage(string msg)
        {
            if (_footerStatus != null && !_footerStatus.IsDisposed) _footerStatus.Text = msg;
        }

        private void UpdateHeaderAndTray()
        {
            EngineSnapshot snap = _snapshot;
            if (snap == null) return;
            string key = string.Format("{0}|{1}|{2}", snap.IsPaused, snap.IsThrottling, snap.RuleCount);
            if (key == _lastTrayKey) return;
            _lastTrayKey = key;

            if (snap.IsPaused)
            {
                _tray.Icon = _iconPaused;
                _tray.Text = "GameMuteHelper · 已暂停";
                _pauseBtn.Text = "恢复";
                _miPause.Text = "恢复监控";
                _statusBadge.Text = "⏸ 已暂停监控";
                _statusBadge.ForeColor = Theme.Amber;
            }
            else
            {
                _tray.Icon = snap.IsThrottling ? _iconMuted : _iconActive;
                string tip = snap.IsThrottling
                    ? string.Format("GameMuteHelper · 后台节流中 ({0})", snap.RuleCount)
                    : string.Format("GameMuteHelper · 监控中 ({0})", snap.RuleCount);
                _tray.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;
                _pauseBtn.Text = "暂停";
                _miPause.Text = "暂停监控";
                _statusBadge.Text = _isAdmin ? "● 监控中 · 管理员" : "● 监控中 · 标准模式";
                _statusBadge.ForeColor = snap.IsThrottling ? Theme.Amber : Theme.Green;
            }
        }

        private void ShowMainWindow()
        {
            if (WindowState == FormWindowState.Minimized)
                WindowState = FormWindowState.Normal;
            if (!ShowInTaskbar)
                ShowInTaskbar = true;

            _snapshot = _engine.LatestSnapshot;
            if (!Visible)
            {
                Show();
                PerformLayout();
                RebuildCardList();
                _engine.RequestRunningScan();
            }
            else
            {
                PerformLayout();
            }
            UpdateHeaderAndTray();
            Invalidate(true);
            Update();
            Activate();
            BringToFront();
        }

        private void OnSessionEnding(object sender, SessionEndingEventArgs e)
        {
            AppLogger.Log("Session ending; restoring audio and performance settings.");
            _engine.StopAndRestore();
        }

        private void ExitApplication()
        {
            if (_exiting) return;
            _exiting = true;
            AppLogger.Log("Exiting GameMuteHelper.");
            try { SystemEvents.SessionEnding -= OnSessionEnding; } catch { }
            try { if (_uiHeartbeatTimer != null) { _uiHeartbeatTimer.Stop(); _uiHeartbeatTimer.Dispose(); } } catch { }
            try { if (_focusWatcher != null) _focusWatcher.Dispose(); } catch { }
            try { if (_wheelFilter != null) Application.RemoveMessageFilter(_wheelFilter); } catch { }
            try { _engine.Dispose(); } catch { }
            try { if (_tray != null) { _tray.Visible = false; _tray.Dispose(); } } catch { }
            try { if (_debounceMenu != null) _debounceMenu.Dispose(); } catch { }
            try { if (_fadeMenu != null) _fadeMenu.Dispose(); } catch { }
            try { if (_tips != null) _tips.Dispose(); } catch { }
            try { if (_iconActive != null) _iconActive.Dispose(); } catch { }
            try { if (_iconMuted != null) _iconMuted.Dispose(); } catch { }
            try { if (_iconPaused != null) _iconPaused.Dispose(); } catch { }
            try
            {
                lock (_iconCacheSync)
                {
                    foreach (Image img in _iconCache.Values) { try { img.Dispose(); } catch { } }
                    _iconCache.Clear();
                }
            }
            catch { }
            Application.Exit();
        }
    }
}
