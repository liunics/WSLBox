using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace WSLBox
{
    internal sealed class FileModel : INotifyPropertyChanged
    {
        public Entry Entry { get; set; }
        public string Label { get { return String.IsNullOrEmpty(Entry.DisplayName) ? Entry.Name : Entry.DisplayName; } }
        public string Path { get { return Entry.Path; } }
        private ImageSource icon;
        public bool ThumbnailPending { get; set; }
        private bool dropTarget;
        public bool IsDropTarget
        {
            get { return dropTarget; }
            set { if (dropTarget != value) { dropTarget = value; Changed("IsDropTarget"); } }
        }
        public ImageSource Icon { get { return icon; } set { icon = value; Changed("Icon"); } }
        public event PropertyChangedEventHandler PropertyChanged;
        private void Changed(string name) { if (PropertyChanged != null) PropertyChanged(this, new PropertyChangedEventArgs(name)); }
        public void Update(Entry entry, ImageSource image)
        {
            string label = Entry == null ? null : Label, path = Entry == null ? null : Path;
            if (Entry == null || Entry.Path != entry.Path || Entry.Modified != entry.Modified || Entry.Size != entry.Size
                || Entry.IconKey != entry.IconKey || Entry.CanThumbnail != entry.CanThumbnail) ThumbnailPending = entry.CanThumbnail;
            Entry = entry;
            if (!Object.ReferenceEquals(Icon, image)) Icon = image;
            if (label != Label) Changed("Label");
            if (path != Path) Changed("Path");
        }
    }

    internal sealed class BoxForm : Window
    {
        private readonly Settings settings;
        private readonly BoxWorkspace workspace;
        private static readonly string backendPath = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "backend.py");
        private WslClient wsl;
        private readonly FolderHistory history = new FolderHistory();
        private readonly Border plate = new Border();
        private readonly Grid body = new Grid();
        private readonly TextBlock title = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock environmentLabel = new TextBlock { FontSize = 10, Foreground = Theme.Muted,
            TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly Image distroIcon = new Image { Source = Theme.LinuxIcon, Width = 20, Height = 20, Stretch = Stretch.Uniform,
            Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
        private readonly DockPanel caption = new DockPanel { Margin = new Thickness(4, 0, 8, 0) };
        private readonly Border captionSurface = new Border { Margin = new Thickness(0, 2, 0, 2), Padding = new Thickness(4, 0, 4, 0),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
        private readonly Grid header = new Grid { Height = HeaderHeight, Background = Brushes.Transparent };
        private double headerMinimumWidth;
        private string activeLinuxUser;
        private readonly TextBlock status = new TextBlock();
        private bool statusInCaption;
        private readonly ListBox list = new ListBox();
        private readonly WrapPanel filters = new WrapPanel();
        private readonly DockPanel categoryBar = new DockPanel();
        private readonly IconGridViewport fileViewport = new IconGridViewport();
        private IconGrid iconGrid;
        private const double MinimumBoxWidth = 280, MinimumBoxHeight = 180, HeaderHeight = 34, StatusHeight = 22;
        private readonly RowDefinition statusRow = new RowDefinition();
        private readonly Button trashTab = new Button();
        private readonly ListBox trashList = new ListBox();
        private readonly TextBlock trashMessage = new TextBlock();
        private bool showingTrash, trashListing;
        private Entry[] listedTrashEntries;
        private string trashDirectory;
        private readonly Image leftGrip = Theme.ResizeHandle(false), rightGrip = Theme.ResizeHandle(true);
        private ScreenEdges resizeEdges;
        private readonly Button viewButton;
        private readonly Button lockButton;
        private readonly Button collapseButton, backButton, forwardButton;
        private readonly Image collapseIcon = Theme.HeaderIcon("collapse");
        private readonly Image expandIcon = Theme.HeaderIcon("expand");
        private readonly DispatcherTimer refreshTimer = new DispatcherTimer();
        private readonly DispatcherTimer noticeTimer = new DispatcherTimer();
        private readonly DispatcherTimer hoverTimer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(120) };
        private bool hoverExpanded;
        private bool Collapsed
        {
            get { return settings.Collapsed && !hoverExpanded; }
            set { hoverTimer.Stop(); hoverExpanded = false; settings.Collapsed = value; }
        }
        private readonly ContextMenu menu = Theme.CreateMenu();
        private readonly ContextMenu fileMenu = Theme.CreateMenu();
        private bool IsContextMenuOpen { get { return contextOpen || fileMenu.IsOpen || (trashList.ContextMenu != null && trashList.ContextMenu.IsOpen); } }
        private List<FileModel> models = new List<FileModel>();
        private bool busy, listing, initialized, opening, dragging, closing, applyingBounds, contextOpen;
        private Entry[] listedEntries;
        private string lastError = "";
        private readonly Dictionary<string, ImageSource> decodedImages = new Dictionary<string, ImageSource>(StringComparer.Ordinal);
        private Point dragStart;
        private FileModel dragOrigin;
        private FileModel highlightedDropFolder;
        private bool showingDropPreview, dropInProgress;
        private static int clipboardWriteVersion;
        private const int ClipboardCannotOpen = unchecked((int)0x800401D0);
        private Rect normalBounds;
        private string lastMonitor;
        private string disconnectedMonitor;
        private Rect boundsBeforeDisconnect;
        private Rect sizingStart = Rect.Empty;
        private bool captionPending, captionMoving, restoringCaption;
        private bool captionCopyPressed;
        private readonly DispatcherTimer captionCopyTimer = new DispatcherTimer(DispatcherPriority.Input);
        private string captionCopyPath;
        private Point captionDownScreen, captionDownLocal, captionOrigin, captionPointer;
        private double captionRatio, captionOffset;
        private PointerSnap captionSnap;
        private Rect[] captionPeers = new Rect[0];
        private Matrix captionTransform;
        private Point captionDevice;
        private string currentFolder;
        private Reply folderLocation;
        private SnapPreview snapPreview;
        private InlineRename renameEditor;
        private int thumbnailGeneration, thumbnailViewport;
        private bool thumbnailRunning;
        private string folderRevision;
        private readonly DispatcherTimer thumbnailTimer = new DispatcherTimer(DispatcherPriority.Background)
            { Interval = TimeSpan.FromMilliseconds(90) };
        private string ListCommand { get { return settings.ShowThumbnails != false ? "list" : "list-icons"; } }
        public Settings Configuration { get { return settings; } }
        public string CurrentFolder { get { return currentFolder; } }
        internal bool IsClosing { get { return closing; } }
        internal bool IsBottomLayer { get { return settings.WindowLayer == "bottom"; } }
        public bool EditingName { get { return renameEditor != null; } }
        public bool CanClose { get { return !closing && !busy && !opening && !dragging && !IsContextMenuOpen && !captionMoving && sizingStart.IsEmpty; } }

        public BoxForm(Settings settings, BoxWorkspace workspace = null)
        {
            this.settings = settings; this.workspace = workspace; settings.Normalize();
            currentFolder = settings.Folder;
            wsl = new WslClient(backendPath, settings.LinuxUser);
            Title = "WSLBox"; WindowStyle = WindowStyle.None; AllowsTransparency = true;
            Icon = Branding.Image;
            Background = Brushes.Transparent; Foreground = Theme.Text;
            FontFamily = new FontFamily("Microsoft YaHei UI"); FontSize = 13;
            ShowInTaskbar = false; Topmost = settings.WindowLayer == "top"; ResizeMode = ResizeMode.CanResize;
            Resources = Theme.Resources(); MinWidth = MinimumBoxWidth;
            Width = settings.Bounds.Width; Height = settings.Bounds.Height; Left = settings.Bounds.Left; Top = settings.Bounds.Top;
            // Clamp to the desktop in WPF device-independent coordinates.
            double left = SystemParameters.VirtualScreenLeft, top = SystemParameters.VirtualScreenTop;
            if (Left + Width < left + 30 || Left > left + SystemParameters.VirtualScreenWidth - 30
                || Top + 36 < top || Top > top + SystemParameters.VirtualScreenHeight - 30)
            { Left = left + 40; Top = top + 40; }
            normalBounds = new Rect(Left, Top, Width, Height);
            if (!(settings.ListWidth >= MinimumBoxWidth) || Double.IsInfinity(settings.ListWidth)) settings.ListWidth = Width;
            if (!(settings.ListHeight >= MinimumBoxHeight) || Double.IsInfinity(settings.ListHeight)) settings.ListHeight = Height;
            StoreNormalBounds();

            var outer = new Grid();
            plate.BorderThickness = new Thickness(1);
            plate.BorderBrush = new SolidColorBrush(Color.FromArgb(65, 200, 214, 233));
            const double rightInset = 7;
            plate.Padding = new Thickness(7, 3, 0, 5);
            var layout = new Grid();
            layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            layout.RowDefinitions.Add(new RowDefinition());
            layout.RowDefinitions.Add(statusRow);
            plate.Child = layout; outer.Children.Add(plate); Content = outer;

            header.Margin = new Thickness(0, 0, rightInset, 0);
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.ColumnDefinitions.Add(new ColumnDefinition());
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var navigation = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            header.Children.Add(navigation);
            backButton = HeaderButton(navigation, "", L10n.T("help.back") + " (Alt+←)", () => HistoryNavigate(false));
            forwardButton = HeaderButton(navigation, "", L10n.T("help.forward") + " (Alt+→)", () => HistoryNavigate(true));
            backButton.Width = forwardButton.Width = 22;
            backButton.Content = Theme.HeaderIcon("back");
            forwardButton.Content = Theme.HeaderIcon("forward");
            UpdateHistoryButtons();
            Grid.SetColumn(caption, 1);
            captionSurface.Style = (Style)Resources["HeaderCaption"];
            DockPanel.SetDock(distroIcon, Dock.Left);
            RenderOptions.SetBitmapScalingMode(distroIcon, BitmapScalingMode.HighQuality);
            caption.Children.Add(distroIcon);
            var captionText = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            captionText.Children.Add(title);
            captionText.Children.Add(environmentLabel);
            captionSurface.Child = captionText;
            caption.Children.Add(captionSurface);
            header.Children.Add(caption);
            var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(actions, 2); header.Children.Add(actions);
            var terminalButton = HeaderButton(actions, ">_", L10n.T("ui.open_in_terminal"), () => { OpenTerminal(); return Done(); });
            terminalButton.FontFamily = new FontFamily("Consolas");
            terminalButton.FontSize = 14;
            System.Windows.Automation.AutomationProperties.SetName(terminalButton, L10n.T("ui.open_in_terminal"));
            viewButton = HeaderButton(actions, "", L10n.T("ui.switch_icons_list"), () => { SetView(settings.ViewMode == "icons" ? "list" : "icons"); return Done(); });
            lockButton = HeaderButton(actions, "◇", L10n.T("ui.lock_position_and_size"), () => { settings.Locked = !settings.Locked; ApplyAppearance(); Persist(); return Done(); });
            HeaderButton(actions, "+", L10n.T("ui.new_box"), () => { NewBox(); return Done(); });
            Button more = null;
            more = HeaderButton(actions, "☰", L10n.T("ui.menu_and_help"), () => { ShowBoxMenu(more); return Done(); });
            menu.PlacementTarget = more; menu.Placement = PlacementMode.Bottom;
            collapseButton = HeaderButton(actions, "", L10n.T("ui.collapse_expand"), () => { ToggleCollapsed(); return Done(); });
            header.MouseLeftButtonDown += (s, e) => {
                if (Ancestor<Button>(e.OriginalSource as DependencyObject) != null) return;
                if (e.ClickCount == 2)
                {
                    captionCopyTimer.Stop();
                    captionCopyPressed = false;
                    captionPending = false; header.ReleaseMouseCapture(); ToggleMaximized();
                    e.Handled = true; return;
                }
                captionCopyPressed = e.ClickCount == 1 && new Rect(captionSurface.RenderSize).Contains(e.GetPosition(captionSurface));
                captionDownLocal = e.GetPosition(this);
                if (!settings.Locked && e.LeftButton == MouseButtonState.Pressed)
                {
                    captionPending = true;
                    captionSnap = PointerSnap.None; captionPeers = null;
                    captionDownScreen = ToDip(PointToScreen(captionDownLocal));
                    captionOrigin = new Point(Left, Top);
                    captionRatio = captionDownLocal.X / Math.Max(1, ActualWidth > 0 ? ActualWidth : Width);
                    captionOffset = captionDownLocal.Y;
                    header.CaptureMouse(); e.Handled = true;
                }
                else if (captionCopyPressed) { header.CaptureMouse(); e.Handled = true; }
            };
            header.MouseMove += (s, e) => {
                if (captionCopyPressed && ExceedsDragThreshold(e.GetPosition(this) - captionDownLocal)) captionCopyPressed = false;
                if (!captionPending || e.LeftButton != MouseButtonState.Pressed) return;
                Point device = PointToScreen(e.GetPosition(this)), pointer = ToDip(device);
                if (!captionMoving)
                {
                    Vector distance = pointer - captionDownScreen;
                    if (!ExceedsDragThreshold(distance)) return;
                    captionMoving = true;
                    if (WindowState == WindowState.Maximized || settings.Maximized || settings.EdgeLayout != "" || IsShellSized())
                    {
                        restoringCaption = true;
                        try { RestoreForDrag(pointer, WorkAreaAt(device)); }
                        finally { restoringCaption = false; }
                        if (!header.IsMouseCaptured) header.CaptureMouse();
                        captionOrigin = new Point(Left, Top); captionPointer = pointer;
                    }
                    else captionPointer = captionDownScreen;
                }
                Point origin = captionOrigin + (pointer - captionPointer);
                if (settings.SnapToEdges != false)
                {
                    var source = PresentationSource.FromVisual(this) as HwndSource;
                    Matrix transform = source == null ? Matrix.Identity : source.CompositionTarget.TransformFromDevice;
                    if (captionPeers == null || transform != captionTransform)
                    {
                        captionTransform = transform;
                        captionPeers = workspace == null ? new Rect[0] : workspace.SnapPeers(this);
                    }
                    origin = WindowGeometry.Magnet(origin, BoundsIn(this).Size, WorkAreaAt(device), captionPeers);
                }
                bool previous = applyingBounds; applyingBounds = true;
                try { Left = origin.X; Top = origin.Y; }
                finally { applyingBounds = previous; }
                captionDevice = device;
                PointerSnap target = WindowGeometry.DetectPointerSnap(pointer, ScreenAreaAt(device));
                if (target != captionSnap)
                {
                    captionSnap = target;
                }
                ShowSnapPreview(target, WorkAreaAt(device));
                e.Handled = true;
            };
            header.MouseLeftButtonUp += (s, e) => {
                bool moved = captionMoving;
                bool copyPath = !moved && captionCopyPressed && new Rect(captionSurface.RenderSize).Contains(e.GetPosition(captionSurface));
                PointerSnap target = captionSnap;
                captionPending = captionMoving = false;
                captionCopyPressed = false;
                captionSnap = PointerSnap.None;
                ClearSnapPreview();
                header.ReleaseMouseCapture();
                if (moved)
                {
                    captionDevice = PointToScreen(e.GetPosition(this));
                    RememberMonitor();
                    if (target == PointerSnap.None) RememberMovedBox();
                    else ApplyPointerSnap(target, WorkAreaAt(captionDevice));
                    if (!busy && !opening) status.Visibility = Visibility.Collapsed;
                }
                else if (copyPath && !String.IsNullOrEmpty(currentFolder))
                {
                    captionCopyPath = currentFolder;
                    captionCopyTimer.Stop();
                    // Let a second click retain the caption's maximize gesture.
                    captionCopyTimer.Interval = TimeSpan.FromMilliseconds(System.Windows.Forms.SystemInformation.DoubleClickTime);
                    captionCopyTimer.Start();
                    e.Handled = true;
                }
            };
            captionCopyTimer.Tick += async (s, e) =>
            {
                captionCopyTimer.Stop();
                if (closing || !IsVisible) return;
                try { await CopyLinuxPaths(new[] { captionCopyPath }); }
                catch (Exception ex) { Report(ex); }
            };
            header.LostMouseCapture += (s, e) => {
                if (restoringCaption) return;
                captionCopyPressed = false;
                bool moved = captionMoving; captionPending = captionMoving = false;
                captionSnap = PointerSnap.None;
                ClearSnapPreview();
                if (moved) { RememberMonitor(); RememberMovedBox(); }
            };
            layout.Children.Add(header);

            body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            body.RowDefinitions.Add(new RowDefinition());
            categoryBar.Margin = new Thickness(0, 3, rightInset, 7);
            ConfigureCategoryButton(trashTab, "trash", L10n.T("ui.trash_tab"));
            trashTab.Visibility = settings.ShowTrashTab != false ? Visibility.Visible : Visibility.Collapsed;
            trashTab.Click += async (s, e) =>
            {
                if (busy || closing || !initialized) return;
                await NavigateTrash(null);
            };
            DockPanel.SetDock(trashTab, Dock.Right);
            categoryBar.Children.Add(trashTab);
            categoryBar.Children.Add(filters);
            body.Children.Add(categoryBar);
            foreach (string[] filter in new[] {
                new[] { "all", L10n.T("ui.all") }, new[] { "folders", L10n.T("ui.folders") },
                new[] { "shortcuts", L10n.T("ui.shortcuts") }, new[] { "documents", L10n.T("ui.documents") },
                new[] { "images", L10n.T("ui.images") }, new[] { "videos", L10n.T("ui.videos") },
                new[] { "audio", L10n.T("ui.audio") }, new[] { "archives", L10n.T("ui.archives") },
                new[] { "other", L10n.T("ui.other") } })
            {
                string key = filter[0];
                var button = new Button();
                ConfigureCategoryButton(button, key, filter[1]);
                button.Visibility = key == "all" ? Visibility.Visible : Visibility.Collapsed;
                button.Click += async (s, e) =>
                {
                    if (busy || closing) return;
                    settings.Filter = key;
                    ApplyFilter();
                    if (showingTrash) await Navigate(currentFolder);
                    else Persist();
                };
                filters.Children.Add(button);
            }
            list.Background = Brushes.Transparent; list.BorderThickness = new Thickness(0);
            list.SelectionMode = SelectionMode.Extended; list.Foreground = Theme.Text;
            list.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((sender, e) => {
                // Recycling must never move an active name editor onto a
                // different file's label when its old row scrolls out of view.
                if (renameEditor != null && (e.VerticalChange != 0 || e.HorizontalChange != 0)) renameEditor.Cancel();
                if (e.VerticalChange != 0 || e.HorizontalChange != 0 || e.ViewportHeightChange != 0 || e.ViewportWidthChange != 0)
                    QueueThumbnails();
            }));
            ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
            ScrollViewer.SetVerticalScrollBarVisibility(list, ScrollBarVisibility.Auto);
            list.Style = (Style)Resources["FileList"];
            list.PreviewMouseLeftButtonDown += (s, e) => {
                dragStart = e.GetPosition(list);
                ClearSelectionOnBlank(list, e.OriginalSource as DependencyObject);
                var item = Ancestor<ListBoxItem>(e.OriginalSource as DependencyObject);
                dragOrigin = item == null ? null : item.DataContext as FileModel;
            };
            list.MouseLeftButtonUp += (s, e) => ClearSelectionOnBlank(list, e.OriginalSource as DependencyObject);
            list.PreviewMouseMove += async (s, e) => {
                if (busy || dragging || dragOrigin == null || e.LeftButton != MouseButtonState.Pressed) return;
                Point current = e.GetPosition(list);
                if (Math.Abs(current.X - dragStart.X) < SystemParameters.MinimumHorizontalDragDistance
                    && Math.Abs(current.Y - dragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;
                try
                {
                    if (!list.SelectedItems.Contains(dragOrigin)) list.SelectedItem = dragOrigin;
                    string[] paths = SelectedPaths();
                    if (paths.Length == 0) return;
                    dragging = true;
                    DragDropEffects effect = ShellContextMenu.Drag(this, paths, effectInProgress =>
                    {
                        if (!showingDropPreview && !dropInProgress)
                            ShowDropPreview(effectInProgress, paths);
                    });
                    ClearDropPreview();
                    if (!dropInProgress && effect != DragDropEffects.None)
                        Notify(L10n.T("ui.drop_submitted"));
                }
                catch (Exception ex) { Report(ex); }
                finally { dragging = false; dragOrigin = null; if (!busy) ClearDropPreview(); }
                await RefreshFolder(false);
            };
            list.AllowDrop = true;
            DragEventHandler previewDrop = (s, e) =>
            {
                string[] paths;
                string target;
                FileModel folder;
                e.Effects = ResolveDrop(e, out paths, out target, out folder);
                HighlightDropFolder(e.Effects == DragDropEffects.None ? null : folder);
                showingDropPreview = true;
                ShowDropPreview(e.Effects, paths, target);
                e.Handled = true;
            };
            list.PreviewDragEnter += previewDrop;
            list.PreviewDragOver += previewDrop;
            list.PreviewDrop += async (s, e) =>
            {
                string[] paths;
                string target;
                FileModel folder;
                DragDropEffects effect = ResolveDrop(e, out paths, out target, out folder);
                e.Effects = effect;
                e.Handled = true;
                if (effect == DragDropEffects.None) { ClearDropPreview(); return; }
                showingDropPreview = dropPreviewVisible = false;
                HighlightDropFolder(folder);
                dropInProgress = true;
                try { await Transfer(paths, target, effect == DragDropEffects.Move); }
                finally
                {
                    dropInProgress = false;
                    HighlightDropFolder(null);
                }
            };
            list.DragLeave += (s, e) => { if (!busy) ClearDropPreview(); };
            var fileViews = new Grid();
            fileViewport.Child = fileViews;
            Grid.SetRow(fileViewport, 1); body.Children.Add(fileViewport);
            fileViews.Children.Add(list);
            trashList.Background = Brushes.Transparent;
            trashList.Foreground = Theme.Text;
            trashList.BorderThickness = new Thickness(0);
            trashList.Style = (Style)Resources["FileList"];
            trashList.Visibility = Visibility.Collapsed;
            trashList.SelectionMode = SelectionMode.Extended;
            foreach (ListBox view in new[] { list, trashList })
            {
                view.Padding = new Thickness(0);
                view.PreviewMouseRightButtonDown += SelectContextItem;
                view.MouseDoubleClick += OpenListLocation;
                if (view == trashList)
                    view.PreviewMouseLeftButtonDown += (sender, e) => ClearSelectionOnBlank(view, e.OriginalSource as DependencyObject);
            }
            var trashMenu = Theme.CreateMenu();
            var openTrashed = AddMenu(trashMenu, L10n.T("ui.open"), OpenTrashSelection);
            var upTrash = AddMenu(trashMenu, L10n.T("ui.trash_parent"), UpTrash);
            trashMenu.Items.Add(new Separator());
            var restoreTrashed = AddMenu(trashMenu, L10n.T("ui.trash_restore"), () => ChangeTrashSelection(false));
            var deleteTrashed = AddMenu(trashMenu, L10n.T("ui.permanently_delete"), () => ChangeTrashSelection(true));
            var restoreAll = AddMenu(trashMenu, L10n.T("ui.trash_restore_all"), () => ChangeTrashSelection(false, true));
            var purgeAll = AddMenu(trashMenu, L10n.T("ui.trash_purge_all"), () => ChangeTrashSelection(true, true));
            trashMenu.Opened += (s, e) =>
            {
                bool selected = trashList.SelectedItems.Count > 0;
                bool atRoot = trashDirectory == null;
                openTrashed.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
                openTrashed.IsEnabled = !busy && trashList.SelectedItems.Count == 1;
                upTrash.IsEnabled = !busy && !atRoot;
                restoreTrashed.Visibility = deleteTrashed.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
                restoreTrashed.IsEnabled = deleteTrashed.IsEnabled = !busy && atRoot && selected;
                restoreAll.Visibility = purgeAll.Visibility = !selected && atRoot ? Visibility.Visible : Visibility.Collapsed;
                restoreAll.IsEnabled = purgeAll.IsEnabled = !busy && !trashListing && trashList.Items.Count > 0;
            };
            trashList.ContextMenu = trashMenu;
            ScrollViewer.SetHorizontalScrollBarVisibility(trashList, ScrollBarVisibility.Disabled);
            ScrollViewer.SetVerticalScrollBarVisibility(trashList, ScrollBarVisibility.Auto);
            fileViews.Children.Add(trashList);
            trashMessage.Foreground = Theme.Muted;
            trashMessage.TextWrapping = TextWrapping.Wrap;
            trashMessage.HorizontalAlignment = HorizontalAlignment.Center;
            trashMessage.VerticalAlignment = VerticalAlignment.Center;
            trashMessage.IsHitTestVisible = false;
            trashMessage.Visibility = Visibility.Collapsed;
            fileViews.Children.Add(trashMessage);
            Grid.SetRow(body, 1); layout.Children.Add(body);
            status.Foreground = Theme.Muted; status.FontSize = 11; status.TextWrapping = TextWrapping.NoWrap;
            status.TextTrimming = TextTrimming.CharacterEllipsis;
            status.Margin = new Thickness(18, 0, 18, 0); status.Visibility = Visibility.Collapsed;
            status.Padding = new Thickness(3, 2, 3, 2);
            status.IsHitTestVisible = false; status.ClipToBounds = true;
            status.Background = Brushes.Transparent;
            status.Foreground = Theme.Text;
            status.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetRow(status, 2); layout.Children.Add(status);
            outer.Children.Add(leftGrip); outer.Children.Add(rightGrip);
            BuildMenus();

            PreviewMouseDown += async (s, e) => {
                if (e.ChangedButton == MouseButton.XButton1 || e.ChangedButton == MouseButton.XButton2)
                { e.Handled = true; await HistoryNavigate(e.ChangedButton == MouseButton.XButton2); }
            };
            PreviewKeyDown += OnKey;
            Activated += (s, e) => QueueBottomPlacement();
            Loaded += async (s, e) => await Initialize();
            MouseEnter += (s, e) => HoverEnter();
            MouseLeave += (s, e) => { hoverTimer.Stop(); if (hoverExpanded) ScheduleHover(120); };
            hoverTimer.Tick += (s, e) => HoverTick();
            IsVisibleChanged += async (s, e) => {
                ++thumbnailGeneration;
                if (IsVisible) { QueueBottomPlacement(); UpdateResizeGrips(); }
                if (!IsVisible) { hoverTimer.Stop(); SetHoverExpanded(false); ClearDropPreview(); }
                if (IsVisible && initialized && !closing)
                {
                    QueueThumbnails();
                    await RefreshFolder(false);
                }
            };
            SourceInitialized += (s, e) =>
            {
                var source = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
                if (source != null)
                {
                    WindowEffects.SetToolWindow(source.Handle);
                    source.AddHook(HandleWindowMessage);
                }
                RememberMonitor();
            };
            Closing += OnClosing;
            Closed += (s, e) => {
                // Normal close, native close, and application shutdown share cleanup.
                PrepareForClose();
            };
            // Persist actual user moves and resizes. Windows also emits layout
            // events while it rearranges monitors, which are not user edits.
            if (workspace == null)
            {
                LocationChanged += (s, e) => RememberBounds();
                SizeChanged += (s, e) => RememberBounds();
            }
            StateChanged += (s, e) => { OnWindowStateChanged(s, e); UpdateResizeGrips(); };
            refreshTimer.Interval = TimeSpan.FromSeconds(5);
            refreshTimer.Tick += async (s, e) => {
                if (!busy && !opening && !listing && !dragging && !captionPending && !IsContextMenuOpen && !Collapsed && WindowState != WindowState.Minimized)
                    await RefreshFolder(false);
            };
            noticeTimer.Interval = TimeSpan.FromSeconds(4);
            noticeTimer.Tick += (s, e) => { if (!busy && !opening) { status.Visibility = Visibility.Collapsed; noticeTimer.Stop(); } };
            thumbnailTimer.Tick += (s, e) =>
            {
                thumbnailTimer.Stop();
                LoadThumbnails();
            };
            UpdateTitle(); SetView(settings.ViewMode, false); ApplyWindowLayout(null);
        }

        private static bool ExceedsDragThreshold(Vector distance)
        {
            return Math.Abs(distance.X) >= SystemParameters.MinimumHorizontalDragDistance
                || Math.Abs(distance.Y) >= SystemParameters.MinimumVerticalDragDistance;
        }

        private IntPtr HandleWindowMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            const int windowPositionChanging = 0x0046, windowPositionChanged = 0x0047, hitTest = 0x0084,
                enterSizeMove = 0x0231, exitSizeMove = 0x0232;
            if (message == windowPositionChanging && settings.WindowLayer == "bottom")
                WindowEffects.KeepBottomPlacement(lParam);
            if (message == windowPositionChanged && !closing)
                UpdateResizeGrips();
            if (message == enterSizeMove)
            {
                WindowEffects.TryGetBounds(this, out sizingStart);
            }
            else if (message == exitSizeMove)
            {
                Rect original = sizingStart;
                sizingStart = Rect.Empty;
                Rect current;
                if (!original.IsEmpty && WindowEffects.TryGetBounds(this, out current)
                    && current != original && WindowState == WindowState.Normal)
                {
                    bool resized = current.Size != original.Size;
                    if (resized) settings.EdgeLayout = "";
                    RememberMonitor();
                    if (resized && iconGrid != null && !Collapsed && !IsShellSized())
                        FinishIconResize(original, current);
                    else
                    {
                        RememberBounds();
                        if (resized && iconGrid == null && !Collapsed && !IsShellSized())
                        {
                            settings.ListWidth = normalBounds.Width;
                            settings.ListHeight = normalBounds.Height;
                        }
                    }
                    Persist();
                }
            }
            else if (message == hitTest && resizeEdges != ScreenEdges.None && !closing && ResizeMode != ResizeMode.NoResize)
            {
                Rect bounds;
                if (!WindowEffects.TryGetBounds(this, out bounds)) return IntPtr.Zero;
                long packed = lParam.ToInt64();
                var point = new Point(unchecked((short)packed), unchecked((short)(packed >> 16)));
                var dpi = VisualTreeHelper.GetDpi(this);
                int edge = WindowEffects.ResizeHit(bounds, point, dpi, resizeEdges);
                if (edge != 0)
                {
                    handled = true;
                    return new IntPtr(edge);
                }
            }
            return IntPtr.Zero;
        }

        private void OnWindowStateChanged(object sender, EventArgs e)
        {
            if (WindowState == WindowState.Minimized) { ++thumbnailGeneration; return; }
            QueueBottomPlacement();
            if (applyingBounds || settings.Collapsed || closing) return;
            if (initialized) QueueThumbnails();
            if (WindowState == WindowState.Maximized)
            {
                // Resuming a minimized maximized window must not overwrite its
                // pre-maximize layout with an empty current edge layout.
                if (!settings.Maximized)
                {
                    settings.MaximizeReturnEdge = settings.EdgeLayout;
                    settings.EdgeLayout = "";
                }
                settings.Maximized = true;
            }
            else if (WindowState == WindowState.Normal)
            {
                settings.Maximized = false;
                string returnEdge = settings.MaximizeReturnEdge;
                settings.MaximizeReturnEdge = "";
                if (returnEdge != "") { settings.EdgeLayout = returnEdge; ApplyWindowLayout(null); }
            }
        }

        private static Task Done() { return Task.FromResult(0); }
        private void ShowSnapPreview(PointerSnap target, Rect work)
        {
            if (closing) return;
            if (target == PointerSnap.None) { ClearSnapPreview(); return; }
            if (snapPreview == null) snapPreview = new SnapPreview(this);
            snapPreview.ShowTarget(target == PointerSnap.Maximize ? work : WindowGeometry.Half(work, target == PointerSnap.Right));
        }
        private void ClearSnapPreview() { if (snapPreview != null) snapPreview.Clear(); }
        private Button HeaderButton(Panel parent, string glyph, string tooltip, Func<Task> action)
        {
            var button = new Button { Content = glyph, ToolTip = tooltip, Style = (Style)Resources["HeaderButton"] };
            System.Windows.Automation.AutomationProperties.SetName(button, tooltip);
            button.Click += async (s, e) => { try { await action(); } catch (Exception ex) { Report(ex); } };
            parent.Children.Add(button); return button;
        }
        private static T Ancestor<T>(DependencyObject node) where T : DependencyObject
        {
            while (node != null)
            {
                T match = node as T; if (match != null) return match;
                if (node is Visual || node is System.Windows.Media.Media3D.Visual3D) node = VisualTreeHelper.GetParent(node);
                else node = LogicalTreeHelper.GetParent(node);
            }
            return null;
        }
        private void ClearSelectionOnBlank(ListBox view, DependencyObject source)
        {
            if (Ancestor<ListBoxItem>(source) != null || Ancestor<ScrollBar>(source) != null) return;
            view.UnselectAll();
            if (view == list) dragOrigin = null;
        }

        private void SelectContextItem(object sender, MouseButtonEventArgs e)
        {
            var view = (ListBox)sender;
            var row = Ancestor<ListBoxItem>(e.OriginalSource as DependencyObject);
            if (row == null) ClearSelectionOnBlank(view, e.OriginalSource as DependencyObject);
            else if (!row.IsSelected) view.SelectedItem = row.DataContext;
        }

        private async void OpenListLocation(object sender, MouseButtonEventArgs e)
        {
            var source = e.OriginalSource as DependencyObject;
            if (Ancestor<ScrollBar>(source) != null) return;
            e.Handled = true;
            if (busy || renameEditor != null) return;
            var row = Ancestor<ListBoxItem>(source);
            var model = row == null ? null : row.DataContext as FileModel;
            if (model != null) await ActivateItem(model);
            else if (sender == trashList) await RevealTrashFolder();
            else Reveal();
        }

        private void BuildMenus()
        {
            AddMenu(menu, L10n.T("ui.folder_settings_ctrl_l_2db86b"), async () => await Configure());
            AddMenu(menu, L10n.T("ui.bound_folder_alt_home_9134c1"), async () => await Home());
            AddMenu(menu, L10n.T("ui.new_folder_ctrl_shift_n_1157ef"), async () => await NewFolder());
            var terminal = AddMenu(menu, L10n.T("ui.open_in_terminal"), () => { OpenTerminal(); return Done(); });
            menu.Opened += (s, e) => terminal.IsEnabled = initialized && !closing && !showingTrash;
            AddMenu(menu, L10n.T("ui.open_linux_trash"), OpenTrash);
            menu.Items.Add(new Separator());
            var views = new MenuItem { Header = L10n.T("ui.view") };
            var sorts = new MenuItem { Header = L10n.T("ui.sort_by") };
            var sizes = new MenuItem { Header = L10n.T("ui.icon_size") };
            views.Items.Add(sizes);
            var choices = new List<MenuItem>();
            foreach (var choice in new[] {
                Tuple.Create(ShellMenuAction.LargeIcons, L10n.T("ui.large_icons")), Tuple.Create(ShellMenuAction.MediumIcons, L10n.T("ui.medium_icons")),
                Tuple.Create(ShellMenuAction.SmallIcons, L10n.T("ui.small_icons")), Tuple.Create(ShellMenuAction.List, L10n.T("ui.list")),
                Tuple.Create(ShellMenuAction.SortName, L10n.T("ui.name")), Tuple.Create(ShellMenuAction.SortSize, L10n.T("ui.size")),
                Tuple.Create(ShellMenuAction.SortType, L10n.T("ui.type")), Tuple.Create(ShellMenuAction.SortModified, L10n.T("ui.date_modified")),
                Tuple.Create(ShellMenuAction.Ascending, L10n.T("ui.ascending")), Tuple.Create(ShellMenuAction.Descending, L10n.T("ui.descending")) })
            {
                ShellMenuAction action = choice.Item1;
                var item = new MenuItem { Header = choice.Item2, Tag = action, IsCheckable = true };
                item.Click += (s, e) => ApplyViewSort(action);
                if (action == ShellMenuAction.List) views.Items.Add(item);
                else if ((int)action < 20) sizes.Items.Add(item);
                else sorts.Items.Add(item);
                choices.Add(item);
            }
            var spacing = new MenuItem { Header = L10n.T("ui.icon_spacing") };
            foreach (var choice in new[] {
                Tuple.Create("compact", L10n.T("ui.icon_spacing_compact")),
                Tuple.Create("standard", L10n.T("ui.icon_spacing_standard")),
                Tuple.Create("roomy", L10n.T("ui.icon_spacing_roomy")) })
            {
                string preset = choice.Item1;
                var option = new MenuItem { Header = choice.Item2, Tag = preset, IsCheckable = true };
                option.Click += (sender, e) =>
                {
                    settings.IconSpacing = preset;
                    SetView("icons");
                };
                spacing.Items.Add(option);
            }
            views.Items.Add(spacing);
            var columns = AddIconColumnsControl(views);
            var gridLines = new MenuItem { Header = L10n.T("ui.icon_grid_lines") };
            foreach (var choice in new[] {
                Tuple.Create(GridLineStyle.Off, L10n.T("ui.grid_lines_off")),
                Tuple.Create(GridLineStyle.Solid, L10n.T("ui.grid_lines_solid")),
                Tuple.Create(GridLineStyle.Dashed, L10n.T("ui.grid_lines_dashed")) })
            {
                var option = new MenuItem { Header = choice.Item2, Tag = choice.Item1, IsCheckable = true };
                option.Click += (sender, e) =>
                {
                    settings.IconGridLineStyle = (GridLineStyle)option.Tag;
                    SetValue(IconGridPanel.LineStyleProperty, settings.IconGridLineStyle);
                    Persist();
                };
                gridLines.Items.Add(option);
            }
            views.Items.Add(gridLines);
            menu.Items.Add(views); menu.Items.Add(sorts);
            var thumbs = new MenuItem { Header = L10n.T("ui.show_thumbnails"), IsCheckable = true, IsChecked = settings.ShowThumbnails != false };
            thumbs.Click += async (s, e) => await ToggleThumbnails();
            var hidden = new MenuItem { Header = L10n.T("ui.show_hidden"), InputGestureText = "Ctrl+H", IsCheckable = true, IsChecked = settings.ShowHidden };
            hidden.Click += async (sender, e) => await ToggleHidden();
            views.Items.Add(new Separator()); views.Items.Add(thumbs); views.Items.Add(hidden);
            menu.Opened += (s, e) => {
                thumbs.IsChecked = settings.ShowThumbnails != false; hidden.IsChecked = settings.ShowHidden;
                columns.IsEnabled = spacing.IsEnabled = gridLines.IsEnabled = iconGrid != null;
                foreach (MenuItem option in gridLines.Items)
                    option.IsChecked = (GridLineStyle)option.Tag == settings.IconGridLineStyle;
                foreach (MenuItem option in spacing.Items)
                    option.IsChecked = (string)option.Tag == settings.IconSpacing;
                foreach (MenuItem item in choices)
                {
                    ShellMenuAction action = (ShellMenuAction)item.Tag;
                    item.IsChecked = action == ShellMenuAction.List ? settings.ViewMode == "list" :
                        action == ShellMenuAction.LargeIcons ? settings.ViewMode == "icons" && settings.IconSize == 64 :
                        action == ShellMenuAction.MediumIcons ? settings.ViewMode == "icons" && settings.IconSize == 42 :
                        action == ShellMenuAction.SmallIcons ? settings.ViewMode == "icons" && settings.IconSize == 24 :
                        action == ShellMenuAction.SortName ? settings.SortBy == "name" : action == ShellMenuAction.SortSize ? settings.SortBy == "size" :
                        action == ShellMenuAction.SortType ? settings.SortBy == "type" : action == ShellMenuAction.SortModified ? settings.SortBy == "modified" :
                        action == ShellMenuAction.Descending ? settings.SortDescending : !settings.SortDescending;
                }
            };
            AddBackgroundTransparencyControl();
            var corners = new MenuItem { Header = L10n.T("ui.window_corners") };
            foreach (bool square in new[] { false, true })
            {
                var option = new MenuItem { Header = L10n.T(square ? "ui.square_corners" : "ui.rounded_corners"), IsCheckable = true };
                corners.SubmenuOpened += (s, e) => option.IsChecked = settings.SquareCorners == square;
                option.Click += (s, e) =>
                {
                    settings.SquareCorners = square;
                    ApplyAppearance();
                    Persist();
                };
                corners.Items.Add(option);
            }
            menu.Items.Add(corners);
            var layers = new MenuItem { Header = L10n.T("ui.window_layer") };
            foreach (string value in new[] { "top", "bottom", "normal" })
            {
                var option = new MenuItem { Header = L10n.T("ui.window_layer_" + value), IsCheckable = true };
                layers.SubmenuOpened += (s, e) => option.IsChecked = settings.WindowLayer == value;
                option.Click += (s, e) =>
                {
                    settings.WindowLayer = value;
                    Topmost = value == "top";
                    if (value == "bottom") QueueBottomPlacement();
                    Persist();
                };
                layers.Items.Add(option);
            }
            menu.Items.Add(layers);
            menu.Items.Add(new Separator());
            AddMenu(menu, L10n.T("ui.restore_window_ctrl_shift_r_2d0a09"), () => { RestoreWindow(); return Done(); });
            var snap = new MenuItem { Header = L10n.T("ui.edge_magnetism"), IsCheckable = true, IsChecked = settings.SnapToEdges != false };
            snap.Click += (s, e) => { settings.SnapToEdges = snap.IsChecked; Persist(); };
            menu.Items.Add(snap);
            var hover = new MenuItem { Header = L10n.T("ui.expand_on_hover"), IsCheckable = true, IsChecked = settings.ExpandOnHover };
            hover.Click += (sender, e) => {
                settings.ExpandOnHover = hover.IsChecked;
                if (!settings.ExpandOnHover) SetHoverExpanded(false);
                Persist();
            };
            menu.Items.Add(hover);
            menu.Opened += (sender, e) => hover.IsChecked = settings.ExpandOnHover;
            AddMenu(menu, L10n.T("ui.new_box_ctrl_n_ff9436"), () => { NewBox(); return Done(); });
            menu.Items.Add(new Separator());
            var startup = new MenuItem { Header = L10n.T("startup.label"), ToolTip = L10n.T("startup.hint"),
                IsCheckable = true, IsEnabled = workspace != null, IsChecked = StartupRegistration.IsEnabled };
            startup.Click += (sender, e) => { if (workspace != null) startup.IsChecked = workspace.ToggleStartAtLogin(); };
            menu.Opened += (sender, e) => startup.IsChecked = StartupRegistration.IsEnabled;
            menu.Items.Add(startup);
            menu.Items.Add(L10n.LanguageMenu(() => workspace == null ? L10n.Preference : workspace.LanguagePreference, value => {
                if (workspace != null) workspace.SetLanguage(value);
            }));
            menu.Items.Add(new Separator());
            AddMenu(menu, L10n.T("ui.close_this_box"), () => { Close(); return Done(); });
            menu.Items.Add(new Separator());
            AddMenu(menu, L10n.T("ui.help_and_shortcuts"), () => { Dialogs.Help(this); return Done(); });
            AddMenu(menu, L10n.T("ui.about"), () => { if (workspace != null) workspace.ShowAbout(this); else Dialogs.About(this); return Done(); });
            AddMenu(menu, L10n.T("ui.exit"), () => { if (workspace != null) workspace.Exit(); else Close(); return Done(); });

            var files = fileMenu;
            MenuItem open = AddMenu(files, L10n.T("ui.open_with_linux_default_app"), async () => await OpenSelected());
            MenuItem openWith = AddMenu(files, L10n.T("ui.linux_open_with"), async () => await OpenWithSelected());
            MenuItem folderTerminal = AddMenu(files, L10n.T("ui.open_in_terminal"), () =>
            {
                string path = SelectedTerminalFolder(list.SelectedItems.Cast<FileModel>().ToArray());
                if (path != null) OpenTerminal(path);
                return Done();
            });
            MenuItem copyPath = AddMenu(files, L10n.T("ui.copy_linux_path"),
                () => CopyLinuxPaths(list.SelectedItems.Cast<FileModel>().Select(model => model.Path)));
            MenuItem rename = AddMenu(files, L10n.T("ui.rename_f2_0b5144"), async () => await RenameSelected());
            MenuItem trash = AddMenu(files, L10n.T("ui.move_to_linux_trash_delete_725a71"), async () => await DeleteSelected(false));
            AddMenu(files, L10n.T("ui.new_folder_ctrl_shift_n_1157ef"), async () => await NewFolder());
            files.Items.Add(new Separator());
            MenuItem copy = AddMenu(files, L10n.T("ui.copy_ctrl_c"), () => CopySelected(false));
            MenuItem cut = AddMenu(files, L10n.T("ui.cut_ctrl_x"), () => CopySelected(true));
            MenuItem paste = AddMenu(files, L10n.T("ui.paste_ctrl_v"), async () => await Paste());
            files.Opened += (s, e) => {
                folderTerminal.Visibility = SelectedTerminalFolder(list.SelectedItems.Cast<FileModel>().ToArray()) != null
                    ? Visibility.Visible : Visibility.Collapsed;
                folderTerminal.IsEnabled = initialized && !busy;
                copyPath.IsEnabled = initialized && list.SelectedItems.Count > 0;
                open.IsEnabled = copy.IsEnabled = cut.IsEnabled = initialized && !busy && list.SelectedItems.Count > 0;
                openWith.IsEnabled = initialized && !busy && list.SelectedItems.Count == 1;
                trash.IsEnabled = initialized && !busy && list.SelectedItems.Count > 0;
                rename.IsEnabled = initialized && !busy && list.SelectedItems.Count == 1;
                try { paste.IsEnabled = initialized && !busy && Clipboard.ContainsFileDropList(); }
                catch { paste.IsEnabled = false; }
            };
            list.PreviewMouseRightButtonUp += async (s, e) => {
                e.Handled = true;
                await NativeContextMenu(PointToScreen(e.GetPosition(this)));
            };
        }
        private static RepeatButton MenuStepper(int step, string label, Action change)
        {
            var button = new RepeatButton { Content = step > 0 ? "▴" : "▾", Width = 22, Height = 16,
                Padding = new Thickness(0), ToolTip = label };
            button.SetResourceReference(StyleProperty, "PanelStepper");
            System.Windows.Automation.AutomationProperties.SetName(button, label);
            button.Click += (sender, e) => change();
            return button;
        }

        private MenuItem AddIconColumnsControl(MenuItem views)
        {
            string label = L10n.T("ui.icon_columns");
            var columns = new MenuItem { Header = label, Resources = Theme.MenuControlResources() };
            var input = new TextBox { MinWidth = 52, MaxLength = 3, Padding = new Thickness(5, 0, 5, 0),
                BorderThickness = new Thickness(0), VerticalContentAlignment = VerticalAlignment.Center,
                TextAlignment = TextAlignment.Center, Background = Brushes.Transparent };
            input.SetResourceReference(Control.ForegroundProperty, SystemColors.WindowTextBrushKey);
            var inputSurface = new Border { Child = input, CornerRadius = new CornerRadius(4, 0, 0, 4) };
            inputSurface.SetResourceReference(Border.BackgroundProperty, SystemColors.WindowBrushKey);
            System.Windows.Automation.AutomationProperties.SetName(input, label);
            int minimum = 1, maximum = 1, committed = 1;
            bool changed = false;
            Func<int, int> clamp = value => Math.Max(minimum, Math.Min(maximum, value));
            Func<int> read = () =>
            {
                int value;
                return Int32.TryParse(input.Text, out value) ? value : committed;
            };
            Action<int> apply = value =>
            {
                if (iconGrid == null) return;
                value = clamp(value);
                input.Text = value.ToString();
                if (value == committed) return;
                committed = settings.IconColumns = value;
                ApplyViewSize();
                changed = true;
            };
            var increase = MenuStepper(1, L10n.T("ui.increase_icon_columns"), () => apply(clamp(read()) + 1));
            var decrease = MenuStepper(-1, L10n.T("ui.decrease_icon_columns"), () => apply(clamp(read()) - 1));
            increase.Focusable = decrease.Focusable = false;
            input.TextChanged += (sender, e) =>
            {
                int value = clamp(read());
                increase.IsEnabled = value < maximum;
                decrease.IsEnabled = value > minimum;
            };
            input.PreviewKeyDown += (sender, e) =>
            {
                if (e.Key == Key.Up || e.Key == Key.Down)
                    apply(clamp(read()) + (e.Key == Key.Up ? 1 : -1));
                else if (e.Key == Key.Enter) apply(read());
                else if (e.Key == Key.Escape && input.Text != committed.ToString()) input.Text = committed.ToString();
                else return;
                input.SelectAll();
                e.Handled = true;
            };
            input.LostKeyboardFocus += (sender, e) => apply(read());
            var steppers = new StackPanel();
            steppers.Children.Add(increase);
            steppers.Children.Add(decrease);
            var stepperSeparator = new Border { Child = steppers, BorderThickness = new Thickness(1, 0, 0, 0) };
            stepperSeparator.SetResourceReference(Border.BorderBrushProperty, SystemColors.ControlDarkBrushKey);
            var controls = new DockPanel { LastChildFill = true };
            DockPanel.SetDock(stepperSeparator, Dock.Right);
            controls.Children.Add(stepperSeparator);
            controls.Children.Add(inputSurface);
            var frame = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5),
                HorizontalAlignment = HorizontalAlignment.Left, Child = controls };
            frame.SetResourceReference(Border.BorderBrushProperty, SystemColors.ControlDarkBrushKey);
            var row = new MenuItem { Header = frame, StaysOpenOnClick = true };
            row.SetResourceReference(StyleProperty, "PanelMenuControl");
            row.GotKeyboardFocus += (sender, e) =>
            {
                if (e.OriginalSource == row && input.Focus()) input.SelectAll();
            };
            RoutedEventHandler load = (sender, e) =>
            {
                if (iconGrid == null) return;
                Rect work = CurrentWorkArea();
                minimum = MinimumIconColumns(work);
                maximum = MaximumIconColumns(work);
                committed = clamp(settings.IconColumns);
                input.Text = committed.ToString();
                increase.IsEnabled = committed < maximum;
                decrease.IsEnabled = committed > minimum;
            };
            RoutedEventHandler save = (sender, e) =>
            {
                apply(read());
                if (!changed) return;
                changed = false;
                Persist();
            };
            menu.Opened += load;
            columns.SubmenuOpened += load;
            columns.SubmenuClosed += save;
            menu.Closed += save;
            columns.Items.Add(row);
            views.Items.Add(columns);
            return columns;
        }

        private void AddBackgroundTransparencyControl()
        {
            string label = L10n.T("ui.background_opacity");
            var transparency = new MenuItem { Header = label, Resources = Theme.MenuControlResources() };
            var slider = new Slider
            {
                Minimum = 0, Maximum = 100, Value = Math.Round((1 - settings.BackgroundOpacity) * 100),
                TickFrequency = 1, IsSnapToTickEnabled = true, IsMoveToPointEnabled = true,
                SmallChange = 1, LargeChange = 10, Width = 150, VerticalAlignment = VerticalAlignment.Center
            };
            slider.SetResourceReference(StyleProperty, "PanelSlider");
            System.Windows.Automation.AutomationProperties.SetName(slider, label);
            var percentage = new TextBlock { MinWidth = 38, Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Right };
            var controls = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 4, 4) };
            controls.Children.Add(slider);
            controls.Children.Add(percentage);
            var steppers = new StackPanel();
            var stepperFrame = new Border { Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5), Child = steppers };
            stepperFrame.SetResourceReference(Border.BorderBrushProperty, SystemColors.ControlDarkBrushKey);
            foreach (int step in new[] { 1, -1 })
            {
                string hint = L10n.T(step > 0 ? "ui.increase_transparency" : "ui.decrease_transparency");
                steppers.Children.Add(MenuStepper(step, hint, () => slider.Value += step));
            }
            controls.Children.Add(stepperFrame);
            var controlItem = new MenuItem { Header = controls, StaysOpenOnClick = true };
            controlItem.SetResourceReference(StyleProperty, "PanelMenuControl");
            transparency.Items.Add(controlItem);
            percentage.Text = (slider.Value / 100).ToString("P0");

            bool changed = false;
            slider.ValueChanged += (sender, e) =>
            {
                percentage.Text = (e.NewValue / 100).ToString("P0");
                settings.BackgroundOpacity = (100 - e.NewValue) / 100;
                ApplyBackgroundOpacity();
                changed = true;
            };
            RoutedEventHandler save = (sender, e) =>
            {
                if (!changed) return;
                changed = false;
                Persist();
            };
            transparency.SubmenuClosed += save;
            menu.Closed += save;
            menu.Items.Add(transparency);
        }
        private void ShowBoxMenu(FrameworkElement target, Point? point = null)
        {
            menu.PlacementTarget = target;
            menu.Placement = point.HasValue ? PlacementMode.RelativePoint : PlacementMode.Bottom;
            menu.HorizontalOffset = point.HasValue ? point.Value.X : 0;
            menu.VerticalOffset = point.HasValue ? point.Value.Y : 0;
            menu.IsOpen = true;
        }
        private async Task NativeContextMenu(Point screen)
        {
            if (closing || IsContextMenuOpen) return;
            FileModel[] selected = list.SelectedItems.Cast<FileModel>().ToArray();
            if (selected.Length == 0)
            {
                // Background and header use exactly the same menu instance,
                // including view, opacity, snapping and bottom close actions.
                ShowBoxMenu(list, list.PointFromScreen(screen));
                return;
            }
            if (busy || !initialized) return;
            string[] paths = selected.Select(m => ShellPath(m.Path)).ToArray();
            string terminalFolder = SelectedTerminalFolder(selected);
            ShellMenuAction action = ShellMenuAction.None;
            bool failed = false;
            contextOpen = true;
            try
            {
                action = ShellContextMenu.Show(this, screen, paths, ShellPath(currentFolder), terminalFolder != null);
            }
            catch (ShellMenuInvocationException ex)
            {
                // The menu was already shown and a command was chosen. A
                // second menu would be unrelated to that command's failure.
                Report(ex);
                return;
            }
            catch (Exception ex)
            {
                Notify(L10n.T("ui.windows_context_menu_unavailable") + ex.Message);
                failed = true;
            }
            finally { contextOpen = false; }
            if (failed)
            {
                fileMenu.PlacementTarget = list;
                fileMenu.Placement = PlacementMode.RelativePoint;
                Point point = list.PointFromScreen(screen);
                fileMenu.HorizontalOffset = point.X;
                fileMenu.VerticalOffset = point.Y;
                fileMenu.IsOpen = true;
                return;
            }
            if (action == ShellMenuAction.CopyLinuxPath)
            {
                try { await CopyLinuxPaths(selected.Select(model => model.Path)); }
                catch (Exception ex) { Report(ex); }
                return;
            }
            if (action == ShellMenuAction.OpenTerminal)
            {
                if (terminalFolder != null) OpenTerminal(terminalFolder);
                return;
            }
            if (action == ShellMenuAction.OpenWithLinux) await OpenWithSelected();
            else if (action == ShellMenuAction.Trash || action == ShellMenuAction.PermanentDelete) await DeleteSelected(action == ShellMenuAction.PermanentDelete);
            else if (action == ShellMenuAction.Rename) await RenameSelected();
            else if (action == ShellMenuAction.OpenLinux) await OpenItems(selected);
            await RefreshFolder(false);
        }
        private MenuItem AddMenu(ContextMenu target, string label, Func<Task> action)
        {
            var item = new MenuItem { Header = MenuText.Clean(label) };
            item.Click += async (s, e) => { try { target.IsOpen = false; await action(); } catch (Exception ex) { Report(ex); } };
            target.Items.Add(item); return item;
        }
        private void NewBox() { if (workspace != null) workspace.CreateBox(this); }
        private void Persist() { if (closing) return; if (workspace != null) workspace.Save(); else RememberBounds(); }
        private void RememberMovedBox()
        {
            Rect work = WorkAreaAt(captionDevice);
            UpdateMinimumWidth(work);
            Rect visible = BoundsIn(this);
            ScreenEdges contact = settings.SnapToEdges == false ? ScreenEdges.None
                : WindowGeometry.Contact(visible, work);
            Size size = new Size(Width, Collapsed ? normalBounds.Height : Height);
            if (iconGrid != null) size = IconWindowSize(size, work);
            else size.Width = Math.Max(size.Width, MinimumWidthFor(work));
            var desired = new Rect(visible.Location, new Size(size.Width, Collapsed ? visible.Height : size.Height));
            Rect settled = WindowGeometry.Contain(WindowGeometry.PreserveContact(desired, work, contact), work);
            normalBounds = new Rect(settled.Location, new Size(settled.Width, Collapsed ? size.Height : settled.Height));
            StoreNormalBounds();
            WindowEffects.ApplyBounds(this, settled, true);
            Persist();
        }
        public void RememberBounds() { RememberBoundsCore(false); }
        private void RememberBoundsCore(bool beforeMaximize)
        {
            if (closing || applyingBounds || WindowState != WindowState.Normal || settings.EdgeLayout != "" || (settings.Collapsed && settings.Maximized)
                || (!beforeMaximize && IsShellSized())) return;
            normalBounds = new Rect(Left, Top, Width, settings.Collapsed ? normalBounds.Height : Height);
            StoreNormalBounds();
        }
        private void StoreNormalBounds()
        {
            // The live rectangle is authoritative. Integers are retained only
            // for old releases reading the same layout file.
            settings.Bounds = SavedWindowBounds.From(normalBounds);
            settings.X = (int)normalBounds.Left; settings.Y = (int)normalBounds.Top;
            settings.Width = (int)normalBounds.Width; settings.Height = (int)normalBounds.Height;
        }
        internal Rect BoundsIn(BoxForm reference)
        {
            Rect native;
            if (WindowEffects.TryGetBounds(this, out native))
                return new Rect(reference.ToDip(native.TopLeft), reference.ToDip(native.BottomRight));
            Point start = reference.ToDip(PointToScreen(new Point(0, 0)));
            Point end = reference.ToDip(PointToScreen(new Point(ActualWidth, ActualHeight)));
            return new Rect(start, end);
        }
        private Point ToDip(Point device)
        {
            var source = PresentationSource.FromVisual(this) as HwndSource;
            return source == null ? device : source.CompositionTarget.TransformFromDevice.Transform(device);
        }
        private Rect WorkAreaAt(Point device)
        {
            var work = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point((int)device.X, (int)device.Y)).WorkingArea;
            return new Rect(ToDip(new Point(work.Left, work.Top)), ToDip(new Point(work.Right, work.Bottom)));
        }
        private Rect ScreenAreaAt(Point device)
        {
            var screen = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point((int)device.X, (int)device.Y)).Bounds;
            return new Rect(ToDip(new Point(screen.Left, screen.Top)), ToDip(new Point(screen.Right, screen.Bottom)));
        }
        private void RememberMonitor()
        {
            var handle = new WindowInteropHelper(this).Handle;
            if (handle == IntPtr.Zero || WindowState == WindowState.Minimized || applyingBounds) return;
            var screens = System.Windows.Forms.Screen.AllScreens;
            // Windows may move the window before the display-change callback.
            // Keep the departed monitor's identity until recovery has run.
            if (lastMonitor != null && !screens.Any(screen => screen.DeviceName == lastMonitor)) return;
            lastMonitor = System.Windows.Forms.Screen.FromHandle(handle).DeviceName;
            // An explicit move or resize supersedes the pre-disconnect placement.
            disconnectedMonitor = null;
        }

        internal bool RepositionAfterDisplayChange(System.Windows.Forms.Screen[] screens)
        {
            // The shell can change the stacking order even when the bounds already match.
            QueueBottomPlacement();
            if (closing || lastMonitor == null) return false;
            var reconnected = disconnectedMonitor == null ? null
                : screens.FirstOrDefault(screen => screen.DeviceName == disconnectedMonitor);
            var monitor = reconnected ?? screens.FirstOrDefault(screen => screen.DeviceName == lastMonitor);
            bool removed = monitor == null;
            if (removed) monitor = screens.FirstOrDefault(screen => screen.Primary);
            if (monitor == null) return false;

            if (removed && disconnectedMonitor == null)
            {
                disconnectedMonitor = lastMonitor;
                boundsBeforeDisconnect = normalBounds;
            }
            bool temporaryPlacement = disconnectedMonitor != null && reconnected == null;
            Rect remembered = disconnectedMonitor == null ? normalBounds : boundsBeforeDisconnect;
            lastMonitor = monitor.DeviceName;
            if (reconnected != null) disconnectedMonitor = null;
            var area = monitor.WorkingArea;
            var work = new Rect(ToDip(new Point(area.Left, area.Top)), ToDip(new Point(area.Right, area.Bottom)));
            UpdateMinimumWidth(work);
            if (iconGrid != null) remembered.Size = IconWindowSize(remembered.Size, work);
            else remembered.Width = Math.Max(remembered.Width, MinimumWidthFor(work));
            Rect restored = temporaryPlacement ? WindowGeometry.TopCenterInWorkArea(remembered, work)
                : WindowGeometry.Restore(remembered, work, null, 0, 0);
            var expected = new Rect(restored.Left, restored.Top, restored.Width, Collapsed ? 44 : restored.Height);
            bool wasMinimized = WindowState == WindowState.Minimized || WindowEffects.IsMinimized(this);
            // Recover a box that was minimized during monitor relocation.
            bool keepMinimized = wasMinimized && !temporaryPlacement && reconnected == null;
            bool moved = normalBounds != restored;
            if (!removed && reconnected == null && !moved && !settings.Maximized && settings.EdgeLayout == ""
                && (keepMinimized || (!wasMinimized && WindowEffects.BoundsMatch(this, expected)))) return false;

            normalBounds = restored;
            StoreNormalBounds();
            bool previous = applyingBounds;
            applyingBounds = true;
            try
            {
                WindowState = WindowState.Normal;
                if (wasMinimized && !keepMinimized && IsVisible) WindowEffects.RestoreIfMinimized(this);
                Left = restored.Left;
                Top = restored.Top;
                ApplyWindowLayout(work);
                if (keepMinimized) WindowState = WindowState.Minimized;
                else if (WindowState == WindowState.Normal && !settings.Maximized && settings.EdgeLayout == "")
                    WindowEffects.ApplyBounds(this, expected);
            }
            finally { applyingBounds = previous; }
            return moved;
        }

        private Rect CurrentWorkArea()
        {
            IntPtr handle = new WindowInteropHelper(this).Handle;
            var source = PresentationSource.FromVisual(this) as HwndSource;
            var dpi = VisualTreeHelper.GetDpi(this);
            Matrix transform = source == null ? new Matrix(1 / dpi.DpiScaleX, 0, 0, 1 / dpi.DpiScaleY, 0, 0) : source.CompositionTarget.TransformFromDevice;
            System.Drawing.Rectangle work;
            if (handle == IntPtr.Zero || source == null)
            {
                Rect saved = normalBounds;
                var device = new System.Drawing.Rectangle((int)Math.Round(saved.Left * dpi.DpiScaleX), (int)Math.Round(saved.Top * dpi.DpiScaleY),
                    Math.Max(1, (int)Math.Round(saved.Width * dpi.DpiScaleX)), Math.Max(1, (int)Math.Round(saved.Height * dpi.DpiScaleY)));
                var screen = System.Windows.Forms.Screen.FromRectangle(device);
                if (screen.Primary) return SystemParameters.WorkArea;
                work = screen.WorkingArea;
            }
            else work = System.Windows.Forms.Screen.FromHandle(handle).WorkingArea;
            Point origin = transform.Transform(new Point(work.Left, work.Top));
            Point end = transform.Transform(new Point(work.Right, work.Bottom));
            return new Rect(origin, end);
        }
        private bool IsShellSized()
        {
            Rect work = CurrentWorkArea();
            double width = ActualWidth > 0 ? ActualWidth : Width, height = ActualHeight > 0 ? ActualHeight : Height;
            const double tolerance = 1.5;
            bool top = Math.Abs(Top - work.Top) <= tolerance, fullHeight = Math.Abs(height - work.Height) <= tolerance;
            bool left = Math.Abs(Left - work.Left) <= tolerance;
            bool fullWidth = Math.Abs(width - work.Width) <= tolerance;
            bool halfWidth = Math.Abs(width - work.Width / 2) <= tolerance;
            bool right = Math.Abs(Left - (work.Left + work.Width / 2)) <= tolerance;
            return top && fullHeight && ((left && fullWidth) || (halfWidth && (left || right)));
        }
        private void RestoreWindow()
        {
            RestoreBoundsAt(null, CurrentWorkArea(), false, true);
            Persist();
        }
        private void RestoreForDrag(Point pointer, Rect work)
        {
            RestoreBoundsAt(pointer, work, Collapsed);
        }
        private void RestoreBoundsAt(Point? pointer, Rect work, bool keepCollapsed, bool unlock = false)
        {
            Rect remembered = normalBounds;
            if (iconGrid != null) remembered.Size = IconWindowSize(remembered.Size, work);
            Rect restore = WindowGeometry.Restore(remembered, work, pointer, captionRatio, captionOffset);
            bool previous = applyingBounds; applyingBounds = true;
            try
            {
                settings.Maximized = false; settings.EdgeLayout = ""; settings.MaximizeReturnEdge = ""; Collapsed = keepCollapsed;
                if (unlock) settings.Locked = false;
                WindowState = WindowState.Normal;
                MinHeight = keepCollapsed ? 42 : 180;
                Width = restore.Width; Height = keepCollapsed ? 44 : restore.Height;
                Left = restore.Left; Top = restore.Top;
                settings.X = (int)Left; settings.Y = (int)Top; settings.Width = (int)restore.Width; settings.Height = (int)restore.Height;
                ApplyAppearance();
                // Appearance uses integer persisted bounds; restore the exact
                // live rectangle last so fractional sizes cannot lose a row.
                Width = restore.Width; Height = keepCollapsed ? 44 : restore.Height;
                Left = restore.Left; Top = restore.Top;
                normalBounds = restore; StoreNormalBounds();
            }
            finally { applyingBounds = previous; }
        }
        private void ToggleMaximized()
        {
            if (WindowState == WindowState.Maximized || settings.Maximized)
            {
                if (settings.MaximizeReturnEdge != "")
                {
                    settings.Maximized = false; Collapsed = false; settings.EdgeLayout = settings.MaximizeReturnEdge;
                    settings.MaximizeReturnEdge = ""; ApplyWindowLayout(null); Persist();
                }
                else { RestoreBoundsAt(null, CurrentWorkArea(), false); Persist(); }
                return;
            }
            settings.MaximizeReturnEdge = settings.EdgeLayout;
            RememberBoundsCore(true);
            Collapsed = false; settings.EdgeLayout = ""; settings.Maximized = true;
            ApplyWindowLayout(null); Persist();
        }
        private void ApplyPointerSnap(PointerSnap target, Rect work)
        {
            if (target == PointerSnap.Maximize) settings.MaximizeReturnEdge = settings.EdgeLayout;
            RememberBoundsCore(target == PointerSnap.Maximize);
            Collapsed = false;
            settings.Maximized = target == PointerSnap.Maximize;
            settings.EdgeLayout = target == PointerSnap.Left ? "left" : target == PointerSnap.Right ? "right" : "";
            ApplyWindowLayout(work); Persist();
        }
        private void QueueBottomPlacement()
        {
            if (settings.WindowLayer != "bottom" || closing) return;
            // Activation can raise the window. Put it back after native processing
            // without changing the keyboard focus or the box's bounds.
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (settings.WindowLayer == "bottom" && !closing && IsVisible && WindowState != WindowState.Minimized)
                    WindowEffects.SendToBottom(this);
            }));
        }

        public void ShowInBackground()
        {
            if (!closing) WindowEffects.ShowInBackground(this);
        }
        public void ShowFromDesktop() { ShowInBackground(); }
        public void ShowFromTray()
        {
            if (closing) return;
            Show();
            if (WindowState == WindowState.Minimized) WindowState = settings.Maximized ? WindowState.Maximized : WindowState.Normal;
            Activate();
        }
        private void UpdateTitle()
        {
            string path = (currentFolder ?? "").TrimEnd('/');
            string name = !String.IsNullOrWhiteSpace(settings.Title) ? settings.Title :
                path.Length == 0 ? (String.IsNullOrEmpty(settings.Distro) ? L10n.T("ui.folder_box") : settings.Distro) : path.Split('/').Last();
            string user = activeLinuxUser ?? settings.LinuxUser;
            string identity = String.IsNullOrEmpty(user) ? settings.Distro : user + "@" + settings.Distro;
            Visibility iconVisibility = settings.ShowDistributionIcon ? Visibility.Visible : Visibility.Collapsed;
            if (name != title.Text || identity != environmentLabel.Text || distroIcon.Visibility != iconVisibility)
            {
                title.Text = name;
                environmentLabel.Text = identity;
                distroIcon.Visibility = iconVisibility;
                header.Measure(new Size(Double.PositiveInfinity, HeaderHeight));
                headerMinimumWidth = Math.Ceiling(header.DesiredSize.Width + plate.Padding.Left + plate.Padding.Right
                    + plate.BorderThickness.Left + plate.BorderThickness.Right);
                Rect work = CurrentWorkArea();
                UpdateMinimumWidth(work);
                if (IsLoaded && !closing && normalBounds.Width < MinimumWidthFor(work)) ApplyViewSize();
            }
            string environmentDetails = identity;
            if (!String.IsNullOrEmpty(activeLinuxUser) && String.IsNullOrEmpty(settings.LinuxUser))
                environmentDetails += " (" + L10n.T("ui.default_linux_user") + ")";
            string captionDetails = title.Text + "\n" + environmentDetails + L10n.T("ui.current_folder") + currentFolder
                + L10n.T("ui.bound_folder") + settings.Folder + "\n" + models.Count + L10n.T("ui.items")
                + "\n\n" + L10n.T("ui.copy_current_folder_s_linux_path");
            if (statusInCaption && status.Visibility == Visibility.Visible && !String.IsNullOrEmpty(status.Text)
                && status.Text != models.Count + L10n.T("ui.items"))
                captionDetails += "\n\n" + status.Text;
            title.ToolTip = captionDetails;
            captionSurface.ToolTip = captionDetails;
            distroIcon.ToolTip = environmentDetails;
            Title = "WSLBox · " + title.Text;
        }

        private async void LoadDistributionIcon(string icon)
        {
            if (!settings.ShowDistributionIcon) return;
            string distro = settings.Distro;
            distroIcon.Source = Theme.LinuxIcon;
            ImageSource image = await WslSetup.DistributionIcon(distro, icon);
            if (!closing && settings.ShowDistributionIcon && settings.Distro == distro && image != null) distroIcon.Source = image;
        }
        private void ApplyBackgroundOpacity()
        {
            // A zero-alpha pixel in a layered window lets mouse events through.
            byte alpha = (byte)Math.Max(1, Math.Round(255 * settings.BackgroundOpacity));
            plate.Background = new SolidColorBrush(Color.FromArgb(alpha, 15, 19, 26));
        }

        private void ApplyAppearance()
        {
            ApplyBackgroundOpacity();
            plate.CornerRadius = new CornerRadius(settings.SquareCorners ? 0 : 10);
            lockButton.FontFamily = new FontFamily("Segoe MDL2 Assets");
            lockButton.FontSize = 16;
            lockButton.Content = settings.Locked ? "\uE72E" : "\uE785";
            lockButton.ToolTip = settings.Locked ? L10n.T("ui.locked_click_to_unlock_position_and_size") : L10n.T("ui.lock_position_and_size");
            collapseButton.Content = Collapsed ? expandIcon : collapseIcon;
            body.Visibility = Collapsed ? Visibility.Collapsed : Visibility.Visible;
            statusRow.Height = new GridLength(Collapsed ? 0 : StatusHeight);
            ResizeMode = settings.Locked || Collapsed ? ResizeMode.NoResize : ResizeMode.CanResize;
            UpdateResizeGrips();
            if (Collapsed) status.Visibility = Visibility.Collapsed;
        }

        private void UpdateResizeGrips()
        {
            bool resizable = !closing && !Collapsed && !settings.Locked && !settings.Maximized && WindowState == WindowState.Normal;
            const ScreenEdges sides = ScreenEdges.Left | ScreenEdges.Right;
            resizeEdges = resizable ? sides | ScreenEdges.Bottom : ScreenEdges.None;
            Rect bounds;
            if (resizable && WindowEffects.TryGetBounds(this, out bounds))
            {
                var handle = new WindowInteropHelper(this).Handle;
                var area = System.Windows.Forms.Screen.FromHandle(handle).WorkingArea;
                var contact = WindowGeometry.Contact(bounds, new Rect(area.Left, area.Top, area.Width, area.Height));
                resizeEdges &= ~(contact & sides);
            }
            leftGrip.Visibility = WindowEffects.CanResizeCorner(resizeEdges, ScreenEdges.Left) ? Visibility.Visible : Visibility.Collapsed;
            rightGrip.Visibility = WindowEffects.CanResizeCorner(resizeEdges, ScreenEdges.Right) ? Visibility.Visible : Visibility.Collapsed;
        }
        private void ApplyWindowLayout(Rect? requestedWork)
        {
            if (closing) return;
            bool previous = applyingBounds; applyingBounds = true;
            try
            {
                ApplyAppearance();
                Rect work = requestedWork ?? CurrentWorkArea();
                UpdateMinimumWidth(work);
                if (Collapsed)
                {
                    Rect edge = WindowGeometry.Half(work, settings.EdgeLayout == "right");
                    WindowState = WindowState.Normal; MinHeight = 42;
                    Width = settings.Maximized ? work.Width : settings.EdgeLayout != "" ? edge.Width : normalBounds.Width;
                    Height = 44;
                    if (settings.Maximized) { Left = work.Left; Top = work.Top; }
                    else if (settings.EdgeLayout != "")
                    {
                        Left = edge.Left; Top = edge.Top;
                        WindowEffects.ApplyBounds(this, new Rect(edge.Left, edge.Top, edge.Width, Height), true);
                    }
                }
                else if (hoverExpanded && settings.Maximized)
                {
                    WindowState = WindowState.Normal; MinHeight = 180;
                    Left = work.Left; Top = work.Top; Width = work.Width; Height = work.Height;
                }
                else
                {
                    MinHeight = 180; Width = normalBounds.Width; Height = normalBounds.Height;
                    if (requestedWork.HasValue && settings.Maximized)
                    {
                        WindowState = WindowState.Normal;
                        Left = requestedWork.Value.Left + Math.Max(0, (requestedWork.Value.Width - Width) / 2);
                        Top = requestedWork.Value.Top + 20;
                    }
                    WindowState = settings.Maximized ? WindowState.Maximized : WindowState.Normal;
                    if (!settings.Maximized && settings.EdgeLayout != "")
                    {
                        Rect edge = WindowGeometry.Half(work, settings.EdgeLayout == "right");
                        Width = edge.Width; Height = edge.Height; Left = edge.Left; Top = edge.Top;
                        WindowEffects.ApplyBounds(this, edge, true);
                    }
                }
            }
            finally { applyingBounds = previous; }
        }
        private void ScheduleHover(int milliseconds)
        {
            hoverTimer.Stop(); hoverTimer.Interval = TimeSpan.FromMilliseconds(milliseconds); hoverTimer.Start();
        }
        private bool HoverBlocked(bool expanding)
        {
            return dragging || captionPending || !sizingStart.IsEmpty || IsContextMenuOpen || menu.IsOpen || renameEditor != null
                || OwnedWindows.Cast<Window>().Any(window => window.IsVisible)
                || (!expanding && (busy || opening));
        }
        private void HoverEnter()
        {
            hoverTimer.Stop();
            if (closing || !IsVisible || !settings.ExpandOnHover || !settings.Collapsed || hoverExpanded) return;
            if (HoverBlocked(true)) { ScheduleHover(80); return; }
            SetHoverExpanded(true);
        }
        private void HoverTick()
        {
            hoverTimer.Stop();
            if (closing || !IsVisible || !settings.ExpandOnHover) return;
            if (IsMouseOver == hoverExpanded) return;
            if (HoverBlocked(IsMouseOver)) { ScheduleHover(80); return; }
            SetHoverExpanded(IsMouseOver && settings.Collapsed);
        }
        private void SetHoverExpanded(bool expanded)
        {
            expanded = expanded && settings.ExpandOnHover && settings.Collapsed && !closing;
            if (hoverExpanded == expanded) return;
            hoverExpanded = expanded; ++thumbnailGeneration;
            ApplyWindowLayout(null);
            if (expanded && initialized && IsVisible) QueueThumbnails();
        }
        private void ToggleCollapsed()
        {
            if (!Collapsed)
            {
                if (WindowState == WindowState.Maximized) settings.Maximized = true;
                else RememberBounds();
            }
            Collapsed = !Collapsed; ++thumbnailGeneration;
            if (!Collapsed && !settings.Maximized && settings.EdgeLayout == "" && !CurrentWorkArea().Contains(normalBounds))
            {
                ApplyViewSize();
                WindowEffects.ApplyBounds(this, normalBounds, true);
            }
            else ApplyWindowLayout(null);
            Persist();
            if (!Collapsed) QueueThumbnails();
        }

        private Thickness IconListPadding()
        {
            double left = plate.BorderThickness.Left + plate.Padding.Left;
            double right = plate.BorderThickness.Right + plate.Padding.Right + Theme.FileScrollbarWidth;
            return new Thickness(Math.Max(0, right - left), 0, Math.Max(0, left - right), 0);
        }

        private double IconWidthOverhead()
        {
            Thickness padding = IconListPadding();
            return plate.BorderThickness.Left + plate.BorderThickness.Right + plate.Padding.Left
                + plate.Padding.Right + Theme.FileScrollbarWidth + padding.Left + padding.Right;
        }

        private double IconHeightOverhead(double width)
        {
            double categoryWidth = Math.Max(0, width - plate.BorderThickness.Left - plate.BorderThickness.Right
                - plate.Padding.Left - plate.Padding.Right);
            categoryBar.Measure(new Size(categoryWidth, Double.PositiveInfinity));
            return plate.BorderThickness.Top + plate.BorderThickness.Bottom + plate.Padding.Top + plate.Padding.Bottom
                + HeaderHeight + Math.Max(40, categoryBar.DesiredSize.Height) + StatusHeight;
        }

        private double MinimumWidthFor(Rect work)
        {
            return Math.Min(work.Width, Math.Max(MinimumBoxWidth, headerMinimumWidth));
        }

        private void UpdateMinimumWidth(Rect work)
        {
            double available = settings.EdgeLayout == "" || settings.Maximized ? work.Width : work.Width / 2;
            MinWidth = Math.Min(available, MinimumWidthFor(work));
        }

        private int MinimumIconColumns(Rect work)
        {
            return Math.Max(1, iconGrid.Fit(MinimumWidthFor(work) - IconWidthOverhead()));
        }

        private int MaximumIconColumns(Rect work)
        {
            return Math.Min(512, Math.Max(MinimumIconColumns(work), iconGrid.Fit(work.Width - IconWidthOverhead())));
        }

        private Size IconWindowSize(Size fallback, Rect work)
        {
            double horizontal = IconWidthOverhead();
            int minimum = MinimumIconColumns(work);
            int maximum = MaximumIconColumns(work);
            int columns = Math.Max(minimum, Math.Min(maximum, settings.IconColumns));
            double width = Math.Max(MinimumWidthFor(work), Math.Min(work.Width, horizontal + iconGrid.Extent(columns)));
            double vertical = IconHeightOverhead(width);
            int minRows = Math.Max(1, iconGrid.CoverRows(MinimumBoxHeight - vertical));
            int maxRows = Math.Max(minRows, iconGrid.FitRows(work.Height - vertical));
            int desired = settings.IconRows.GetValueOrDefault();
            if (desired == 0) desired = iconGrid.NearestRows(fallback.Height - vertical);
            int rows = Math.Max(minRows, Math.Min(maxRows, desired));
            double height = Math.Min(Math.Max(MinimumBoxHeight, work.Height), vertical + iconGrid.Offset(rows));
            return new Size(width, height);
        }

        private void ApplyViewSize(bool keepRight = false)
        {
            Rect work = CurrentWorkArea();
            UpdateMinimumWidth(work);
            double right = normalBounds.Right;
            if (iconGrid != null) normalBounds.Size = IconWindowSize(normalBounds.Size, work);
            else normalBounds.Size = new Size(Math.Max(settings.ListWidth, MinimumWidthFor(work)), settings.ListHeight);
            if (keepRight) normalBounds.X = right - normalBounds.Width;
            normalBounds = WindowGeometry.Restore(normalBounds, work, null, 0, 0);
            StoreNormalBounds();
            if (WindowState == WindowState.Minimized || settings.Maximized || settings.EdgeLayout != "") return;
            bool previous = applyingBounds;
            applyingBounds = true;
            try
            {
                Left = normalBounds.Left;
                Top = normalBounds.Top;
                ApplyWindowLayout(null);
                if (keepRight && !Collapsed) WindowEffects.ApplyBounds(this, normalBounds, true);
            }
            finally { applyingBounds = previous; }
        }

        private void FinishIconResize(Rect original, Rect current)
        {
            Rect logical = new Rect(ToDip(current.TopLeft), ToDip(current.BottomRight));
            Rect work = CurrentWorkArea();
            if (current.Width != original.Width)
                settings.IconColumns = Math.Max(MinimumIconColumns(work), iconGrid.Fit(logical.Width - IconWidthOverhead()));
            Size fitted = IconWindowSize(logical.Size, work);
            if (current.Height != original.Height)
                settings.IconRows = Math.Max(1, iconGrid.NearestRows(logical.Height - IconHeightOverhead(fitted.Width)));
            normalBounds = logical;
            ApplyViewSize(current.Left != original.Left && current.Right == original.Right);
        }

        private void FitInitialIconHeight()
        {
            if (iconGrid == null || settings.IconRows != 0 || listedEntries == null) return;
            Rect work = CurrentWorkArea();
            double width = IconWindowSize(normalBounds.Size, work).Width;
            int columns = Math.Max(1, iconGrid.Fit(width - IconWidthOverhead()));
            double chrome = IconHeightOverhead(width);
            int rows = (int)Math.Ceiling(list.Items.Count / (double)columns);
            settings.IconRows = Math.Max(1, Math.Min(rows, iconGrid.FitRows(work.Height - chrome)));
            ApplyViewSize();
            Persist();
        }

        private void SetView(string mode, bool save = true)
        {
            if (renameEditor != null) renameEditor.Cancel();
            string previousMode = settings.ViewMode;
            settings.ViewMode = mode == "list" ? "list" : "icons";
            bool icons = settings.ViewMode == "icons";
            viewButton.Content = Theme.HeaderIcon(icons ? "list" : "grid");
            viewButton.ToolTip = icons ? L10n.T("ui.switch_to_list") : L10n.T("ui.switch_to_icons");
            int iconSize = settings.IconSize;
            iconGrid = icons ? new IconGrid(iconSize, settings.IconSpacing) : null;
            SetValue(IconGridPanel.LineStyleProperty, settings.IconGridLineStyle);
            fileViewport.SetGrid(iconGrid);
            var panel = new FrameworkElementFactory(icons ? typeof(IconGridPanel) : typeof(VirtualizingStackPanel));
            Style itemStyle = (Style)Resources["FileItem"];
            if (icons)
            {
                panel.SetValue(IconGridPanel.GridProperty, iconGrid);
                itemStyle = new Style(typeof(ListBoxItem), itemStyle);
                itemStyle.Setters.Add(new Setter(MarginProperty, new Thickness(0)));
                if (settings.IconColumns == 0)
                    settings.IconColumns = Math.Max(MinimumIconColumns(CurrentWorkArea()), iconGrid.Nearest(normalBounds.Width - IconWidthOverhead()));
                if (!settings.IconRows.HasValue)
                    settings.IconRows = previousMode == "list" ? 0
                        : Math.Max(1, iconGrid.NearestRows(normalBounds.Height - IconHeightOverhead(normalBounds.Width)));
            }
            var itemsPanel = new ItemsPanelTemplate(panel);
            var itemTemplate = (DataTemplate)XamlReader.Parse(icons
                ? "<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'><StackPanel VerticalAlignment='Center' ToolTip='{Binding Path}'><Image Source='{Binding Icon}' Width='" + iconSize + "' Height='" + iconSize + "' Margin='0,0,0,4'/><TextBlock Name='FileName' Text='{Binding Label}' TextAlignment='Center' TextWrapping='Wrap' TextTrimming='CharacterEllipsis' LineHeight='15' LineStackingStrategy='BlockLineHeight' Height='30' FontSize='12'/></StackPanel></DataTemplate>"
                : @"<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'><DockPanel Height='29' ToolTip='{Binding Path}'><Image Source='{Binding Icon}' Width='20' Height='20' Margin='3,0,9,0' DockPanel.Dock='Left'/><TextBlock Name='FileName' Text='{Binding Label}' VerticalAlignment='Center' TextTrimming='CharacterEllipsis' Margin='0,0,10,0'/></DockPanel></DataTemplate>");
            foreach (ListBox view in new[] { list, trashList })
            {
                view.ItemsPanel = itemsPanel;
                view.ItemTemplate = itemTemplate;
                view.ItemContainerStyle = itemStyle;
                view.Padding = icons ? IconListPadding() : new Thickness(0);
                VirtualizingStackPanel.SetIsVirtualizing(view, !icons);
                VirtualizingStackPanel.SetVirtualizationMode(view, VirtualizationMode.Recycling);
            }
            if (icons || previousMode != settings.ViewMode || normalBounds.Width < MinWidth) ApplyViewSize();
            FitInitialIconHeight();
            QueueThumbnails();
            if (save) Persist();
        }
        private void ConfigureCategoryButton(Button button, string key, string label)
        {
            button.Content = label;
            button.Tag = key;
            button.Style = (Style)Resources["HeaderButton"];
            button.Width = Double.NaN;
            button.Height = 28;
            button.FontSize = 12;
            button.MinWidth = 38;
            button.Padding = new Thickness(6, 0, 6, 0);
            button.Margin = new Thickness(1);
        }
        private void UpdateCategorySelection()
        {
            var selected = new SolidColorBrush(Color.FromRgb(153, 229, 103));
            foreach (Button button in filters.Children)
                button.Foreground = !showingTrash && (string)button.Tag == settings.Filter ? selected : Theme.Text;
            trashTab.Foreground = showingTrash ? selected : Theme.Text;
        }
        private void SetTrashVisible(bool visible)
        {
            if (showingTrash == visible) return;
            showingTrash = visible;
            QueueThumbnails();
            if (renameEditor != null) renameEditor.Cancel();
            list.Visibility = visible ? Visibility.Collapsed : Visibility.Visible;
            trashList.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            trashMessage.Text = L10n.T("ui.trash_loading");
            trashMessage.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            if (!visible)
            {
                trashDirectory = null;
                trashList.ItemsSource = null;
                listedTrashEntries = null;
            }
            UpdateCategorySelection();
        }
        private Task OpenTrashSelection()
        {
            var model = trashList.SelectedItem as FileModel;
            return model == null ? Done() : ActivateItem(model);
        }
        private Task UpTrash()
        {
            if (trashDirectory == null) return Done();
            int slash = trashDirectory.LastIndexOf('/');
            return NavigateTrash(slash < 0 ? null : trashDirectory.Substring(0, slash));
        }
        private const string TrashHistoryPrefix = "trash://";
        private Task<bool> NavigateTrash(string directory) { return Navigate(TrashHistoryPrefix + directory); }
        private void ShowTrashDirectory(string directory, Reply reply)
        {
            if (trashDirectory != directory)
            {
                trashDirectory = directory;
                listedTrashEntries = null;
                trashList.ItemsSource = null;
                trashMessage.Text = L10n.T("ui.trash_loading");
                trashMessage.Visibility = Visibility.Visible;
            }
            SetTrashVisible(true);
            ShowTrashEntries(reply);
        }
        private async Task ChangeTrashSelection(bool permanent, bool all = false)
        {
            if (!showingTrash || trashDirectory != null || busy || opening || !initialized || closing) return;
            if (all && trashListing) return;
            var items = all ? trashList.Items.Cast<FileModel>() : trashList.SelectedItems.Cast<FileModel>();
            string[] tokens = items.Select(model => model.Entry.TrashId).ToArray();
            if (tokens.Length == 0 || tokens.Any(String.IsNullOrEmpty)) return;
            string action = L10n.T(all
                ? (permanent ? "ui.trash_purge_all" : "ui.trash_restore_all")
                : (permanent ? "ui.permanently_delete" : "ui.trash_restore"));
            if (all || permanent)
            {
                string confirmation = permanent
                    ? (all ? L10n.F("ui.trash_confirm_purge_all", tokens.Length) : L10n.F("ui.trash_confirm_purge", tokens.Length))
                    : L10n.F("ui.trash_confirm_restore_all", tokens.Length);
                if (MessageBox.Show(this, confirmation, action, MessageBoxButton.YesNo,
                    permanent ? MessageBoxImage.Warning : MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            }
            busy = true;
            int completed = 0;
            var failures = new List<FileFailure>();
            Notify(L10n.T("ui.working") + action, false);
            try
            {
                foreach (string[] batch in FileActions.Batches(tokens))
                {
                    Reply reply = await wsl.Run(settings.Distro, permanent ? "purge-trash" : "restore-trash",
                        Json.Write(new FileRequest { Paths = batch }));
                    completed += reply.Completed;
                    if (reply.Failures != null) failures.AddRange(reply.Failures);
                }
                if (failures.Count > 0)
                    throw new IOException(completed + L10n.T("ui.item_s_completed") + failures.Count + L10n.T("ui.item_s_failed")
                        + String.Join("\n", failures.Take(6).Select(failure => failure.Path + "：" + failure.Error)));
                Notify(L10n.F(permanent ? "files.deleted_count" : "files.restored_count", completed));
            }
            catch (Exception ex) { Report(ex); }
            finally { busy = false; }
            await RefreshTrash();
        }
        private Task RefreshTrash() { return RefreshFolder(false); }
        private void ShowTrashEntries(Reply reply)
        {
            var entries = (reply.Entries ?? new Entry[0]).OrderBy(entry => entry.DisplayName ?? entry.Name,
                StringComparer.CurrentCultureIgnoreCase).ThenBy(entry => entry.Name, StringComparer.Ordinal).ToArray();
            if (!FileOrdering.SameEntries(listedTrashEntries, entries))
            {
                var selected = new HashSet<string>(trashList.SelectedItems.Cast<FileModel>().Select(model => model.Entry.TrashId));
                var previous = trashList.Items.Cast<FileModel>();
                var updated = UpdateModels(entries, reply.Icons, previous);
                trashList.ItemsSource = updated;
                foreach (FileModel model in updated)
                    if (selected.Contains(model.Entry.TrashId)) trashList.SelectedItems.Add(model);
                listedTrashEntries = entries;
            }
            trashMessage.Text = L10n.T("ui.trash_empty");
            trashMessage.Visibility = entries.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        private static string Category(Entry entry)
        {
            if (entry.IsLink) return "shortcuts";
            if (entry.IsDirectory) return "folders";
            string type = entry.ContentType ?? "";
            string name = entry.Name ?? "";
            int dot = name.LastIndexOf('.');
            string ext = dot >= 0 ? name.Substring(dot).ToLowerInvariant() : "";
            if (ext == ".desktop" || ext == ".lnk" || ext == ".url") return "shortcuts";
            if (type.StartsWith("image/", StringComparison.Ordinal)) return "images";
            if (type.StartsWith("video/", StringComparison.Ordinal)) return "videos";
            if (type.StartsWith("audio/", StringComparison.Ordinal)) return "audio";
            switch (ext)
            {
                case ".mp4": case ".mkv": case ".avi": case ".mov": case ".webm":
                case ".m4v": case ".mpeg": case ".mpg": case ".wmv": case ".ogv":
                    return "videos";
                case ".mp3": case ".wav": case ".flac": case ".m4a": case ".aac":
                case ".ogg": case ".oga": case ".opus": case ".wma": case ".aiff":
                    return "audio";
            }
            if (new[] { ".zip", ".7z", ".tar", ".gz", ".xz", ".bz2", ".rar", ".deb", ".rpm" }.Contains(ext)) return "archives";
            if (type.StartsWith("text/") || new[] { ".pdf", ".doc", ".docx", ".odt", ".xls", ".xlsx", ".ppt", ".pptx" }.Contains(ext)) return "documents";
            return "other";
        }
        private void ApplyFilter()
        {
            if (renameEditor != null) renameEditor.Cancel();
            var selected = new HashSet<string>(list.SelectedItems.Cast<FileModel>().Select(m => m.Path), StringComparer.Ordinal);
            var categories = new HashSet<string>(StringComparer.Ordinal);
            var shown = new List<FileModel>();
            foreach (FileModel model in models)
            {
                string category = Category(model.Entry);
                categories.Add(category);
                if (settings.Filter == "all" || settings.Filter == category) shown.Add(model);
            }
            if (settings.Filter != "all" && !categories.Contains(settings.Filter))
            {
                settings.Filter = "all";
                shown.AddRange(models);
            }
            shown.Sort((left, right) => FileOrdering.Compare(left.Entry, right.Entry, settings.SortBy, settings.SortDescending));
            var current = list.ItemsSource as List<FileModel>;
            if (current == null || !current.SequenceEqual(shown))
            {
                list.ItemsSource = shown;
                foreach (FileModel model in shown) if (selected.Contains(model.Path)) list.SelectedItems.Add(model);
            }
            foreach (Button button in filters.Children)
            {
                string key = (string)button.Tag;
                button.Visibility = key == "all" || categories.Contains(key)
                    ? Visibility.Visible : Visibility.Collapsed;
            }
            UpdateCategorySelection();
            QueueThumbnails();
        }
        private bool ApplyViewSort(ShellMenuAction action)
        {
            if (action == ShellMenuAction.List) { SetView("list"); return true; }
            if (action == ShellMenuAction.LargeIcons || action == ShellMenuAction.MediumIcons || action == ShellMenuAction.SmallIcons)
            {
                settings.IconSize = action == ShellMenuAction.LargeIcons ? 64 : action == ShellMenuAction.SmallIcons ? 24 : 42;
                SetView("icons"); return true;
            }
            if (action == ShellMenuAction.SortName) settings.SortBy = "name";
            else if (action == ShellMenuAction.SortSize) settings.SortBy = "size";
            else if (action == ShellMenuAction.SortType) settings.SortBy = "type";
            else if (action == ShellMenuAction.SortModified) settings.SortBy = "modified";
            else if (action == ShellMenuAction.Ascending) settings.SortDescending = false;
            else if (action == ShellMenuAction.Descending) settings.SortDescending = true;
            else return false;
            ApplyFilter(); Persist(); return true;
        }
        private void ShowEntries(Reply reply)
        {
            if (currentFolder != reply.Path) ++thumbnailGeneration;
            currentFolder = reply.Path;
            folderLocation = new Reply { Path = reply.Path, ShellFolder = reply.ShellFolder, WindowsMounts = reply.WindowsMounts };
            if (String.IsNullOrEmpty(settings.Folder)) settings.Folder = reply.Path;
            folderRevision = reply.Revision;
            Entry[] entries = reply.Entries ?? new Entry[0];
            if (reply.RemovedPaths != null)
            {
                if (entries.Length == 0 && reply.RemovedPaths.Length == 0) return;
                var updated = listedEntries.ToDictionary(entry => entry.Path, StringComparer.Ordinal);
                foreach (string path in reply.RemovedPaths) updated.Remove(path);
                foreach (Entry entry in entries) updated[entry.Path] = entry;
                entries = updated.Values.ToArray();
            }
            if (!FileOrdering.SameEntries(listedEntries, entries))
            {
                ++thumbnailGeneration;
                models = UpdateModels(entries, reply.Icons, models);
                listedEntries = entries; ApplyFilter();
            }
            FitInitialIconHeight();
            if (settings.ShowThumbnails != false) QueueThumbnails();
            UpdateTitle();
        }
        private List<FileModel> UpdateModels(Entry[] entries, LinuxIcon[] source, IEnumerable<FileModel> previous)
        {
            var icons = DecodeImages(source);
            var byId = previous.ToDictionary(model => model.Entry.TrashId ?? model.Path, StringComparer.Ordinal);
            return entries.Select(entry =>
            {
                FileModel model;
                if (!byId.TryGetValue(entry.TrashId ?? entry.Path, out model)) model = new FileModel();
                ImageSource image = model.Entry != null && model.Entry.IconKey == entry.IconKey
                    && model.Entry.Modified == entry.Modified && model.Entry.Size == entry.Size
                    && model.Entry.CanThumbnail == entry.CanThumbnail && model.Entry.IsDirectory == entry.IsDirectory
                    ? model.Icon : EntryIcon(entry, icons);
                model.Update(entry, image);
                return model;
            }).ToList();
        }

        private static ImageSource EntryIcon(Entry entry, Dictionary<string, ImageSource> icons)
        {
            ImageSource image;
            return entry.IconKey != null && icons.TryGetValue(entry.IconKey, out image) ? image : Theme.Fallback(entry.IsDirectory);
        }
        private Dictionary<string, ImageSource> DecodeImages(LinuxIcon[] source)
        {
            var icons = new Dictionary<string, ImageSource>();
            foreach (LinuxIcon icon in source ?? new LinuxIcon[0])
            {
                try
                {
                    ImageSource cached;
                    if (decodedImages.TryGetValue(icon.Key, out cached)) { icons[icon.Key] = cached; continue; }
                    using (var stream = new MemoryStream(Convert.FromBase64String(icon.Png)))
                    {
                        var image = new BitmapImage(); image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad;
                        image.StreamSource = stream; image.EndInit(); image.Freeze(); icons[icon.Key] = image;
                        if (decodedImages.Count >= 512) decodedImages.Clear();
                        decodedImages[icon.Key] = image;
                    }
                }
                catch (Exception ex) { if (!(ex is FormatException) && !(ex is NotSupportedException) && !(ex is ArgumentException)) throw; }
            }
            return icons;
        }
        private bool CanLoadThumbnails
        {
            get { return !closing && !showingTrash && IsVisible && !Collapsed
                && WindowState != WindowState.Minimized && settings.ShowThumbnails != false; }
        }

        private void QueueThumbnails()
        {
            ++thumbnailViewport;
            thumbnailTimer.Stop();
            if (CanLoadThumbnails && !thumbnailRunning) thumbnailTimer.Start();
        }

        private async void LoadThumbnails()
        {
            if (!CanLoadThumbnails || thumbnailRunning) return;
            int generation = thumbnailGeneration;
            int viewport = thumbnailViewport;
            string distro = settings.Distro;
            WslClient client = wsl;
            var visible = new List<FileModel>();
            CollectVisibleThumbnails(list, new Rect(list.RenderSize), visible);
            if (visible.Count == 0) return;
            thumbnailRunning = true;
            try
            {
                for (int offset = 0; offset < visible.Count; offset += 4)
                {
                    if (!CanLoadThumbnails || generation != thumbnailGeneration || viewport != thumbnailViewport) return;
                    var batch = visible.GetRange(offset, Math.Min(4, visible.Count - offset));
                    Reply reply = await client.Run(distro, "thumbnails", Json.Write(batch.Select(model => model.Path).ToArray()));
                    if (!CanLoadThumbnails || generation != thumbnailGeneration || client != wsl) return;
                    var icons = DecodeImages(reply.Icons);
                    foreach (FileModel model in batch)
                    {
                        var result = (reply.Thumbnails ?? new ThumbnailResult[0]).FirstOrDefault(item => item.Path == model.Path);
                        ImageSource image;
                        if (result != null && result.IconKey != null && icons.TryGetValue(result.IconKey, out image))
                            model.Icon = image;
                        model.ThumbnailPending = false;
                    }
                }
            }
            catch { } // Keep type icons and retry on a later view change.
            finally
            {
                thumbnailRunning = false;
                if (viewport != thumbnailViewport || generation != thumbnailGeneration) QueueThumbnails();
            }
        }

        private void CollectVisibleThumbnails(Visual visual, Rect viewport, List<FileModel> matches)
        {
            var row = visual as ListBoxItem;
            if (row != null)
            {
                var model = row.DataContext as FileModel;
                if (model != null && model.ThumbnailPending &&
                    row.TransformToAncestor(list).TransformBounds(new Rect(row.RenderSize)).IntersectsWith(viewport))
                    matches.Add(model);
                return;
            }
            for (int index = 0; index < VisualTreeHelper.GetChildrenCount(visual); index++)
            {
                var child = VisualTreeHelper.GetChild(visual, index) as Visual;
                if (child != null) CollectVisibleThumbnails(child, viewport, matches);
            }
        }
        private Task ToggleThumbnails() { return ToggleListing(false); }
        private Task ToggleHidden() { return ToggleListing(true); }
        private async Task ToggleListing(bool hidden)
        {
            if (busy || !initialized || closing) return;
            if (hidden) settings.ShowHidden = !settings.ShowHidden;
            else settings.ShowThumbnails = settings.ShowThumbnails == false;
            ++thumbnailGeneration; listedEntries = null; Persist(); busy = true;
            try
            {
                Reply reply = await wsl.Run(settings.Distro, ListCommand, currentFolder, settings.ShowHidden);
                if (!closing) ShowEntries(reply);
            }
            catch (Exception ex) { Report(ex); }
            finally { busy = false; }
        }
        private void Notify(string message, bool temporary = true, bool showInCaption = true)
        {
            if (closing) return;
            statusInCaption = showInCaption;
            status.Text = message; status.ToolTip = message; status.Visibility = Collapsed ? Visibility.Collapsed : Visibility.Visible;
            UpdateTitle();
            noticeTimer.Stop(); if (temporary) noticeTimer.Start();
        }
        private void Report(Exception ex)
        {
            if (closing) return;
            Notify(L10n.T("ui.operation_failed") + ex.Message);
            MessageBox.Show(this, ex.Message, "WSLBox", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        private async Task Initialize()
        {
            if (initialized) return;
            busy = true; Notify(L10n.T("ui.connecting_to_wsl"), false);
            try
            {
                Reply info = await wsl.Run(settings.Distro, "info", null);
                if (closing) return;
                if (String.IsNullOrEmpty(settings.Distro)) settings.Distro = info.Distro;
                if (String.IsNullOrEmpty(settings.Folder)) settings.Folder = info.Home;
                currentFolder = settings.Folder;
                activeLinuxUser = info.User;
                LoadDistributionIcon(info.DistributionIcon);
                UpdateTitle();
                initialized = true;
                wsl.PrepareOpen(settings.Distro);
            }
            catch (Exception ex) { Report(ex); }
            finally { busy = false; }
            if (closing) return;
            if (initialized) { await RefreshFolder(true); history.Reset(currentFolder); UpdateHistoryButtons(); }
            refreshTimer.Start();
        }
        private async Task RefreshFolder(bool explicitRequest)
        {
            if (busy || listing || !initialized || closing || renameEditor != null || IsContextMenuOpen
                || (!explicitRequest && !IsVisible)) return;
            bool trash = showingTrash;
            WslClient client = wsl;
            string requested = trash ? trashDirectory : currentFolder;
            string distro = settings.Distro, command = trash ? "list-trash" : ListCommand;
            bool showHidden = !trash && settings.ShowHidden;
            Func<bool> isCurrent = () => !closing && !busy && !dragging && !IsContextMenuOpen && renameEditor == null
                && (explicitRequest || IsVisible) && trash == showingTrash && client == wsl && distro == settings.Distro
                && (trash ? requested == trashDirectory
                    : requested == currentFolder && command == ListCommand && showHidden == settings.ShowHidden);
            listing = true;
            trashListing = trash;
            if (explicitRequest && !trash) Notify(L10n.T("ui.reading_the_folder"), false);
            try
            {
                Reply reply = await client.Run(distro, command, requested, showHidden,
                    trash || explicitRequest || listedEntries == null ? null : folderRevision);
                if (!isCurrent()) return;
                if (trash) ShowTrashEntries(reply);
                else
                {
                    ShowEntries(reply);
                    lastError = "";
                    if (explicitRequest) Notify(models.Count + L10n.T("ui.items"));
                }
            }
            catch (Exception ex)
            {
                if (!isCurrent()) return;
                string message = L10n.T("ui.read_failed") + ex.Message;
                if (trash)
                {
                    trashList.ItemsSource = null;
                    listedTrashEntries = null;
                    trashMessage.Text = message;
                    trashMessage.Visibility = Visibility.Visible;
                }
                else
                {
                    models.Clear();
                    listedEntries = null;
                    ApplyFilter();
                    Notify(message);
                    if (explicitRequest && lastError != ex.Message) Report(ex);
                    lastError = ex.Message;
                }
            }
            finally { listing = trashListing = false; }
        }
        private async Task<bool> Navigate(string path, int historyStep = 0)
        {
            if (busy || !initialized || closing) return false;
            if (showingTrash && path == currentFolder && listedEntries != null)
            {
                SetTrashVisible(false);
                CompleteNavigation(currentFolder, historyStep, models.Count);
                await RefreshFolder(false);
                return true;
            }
            busy = true; Notify(L10n.T("ui.opening_the_folder"), false);
            try
            {
                bool trash = path.StartsWith(TrashHistoryPrefix, StringComparison.Ordinal);
                string directory = trash && path.Length > TrashHistoryPrefix.Length ? path.Substring(TrashHistoryPrefix.Length) : null;
                Reply reply = trash
                    ? await wsl.Run(settings.Distro, "list-trash", directory)
                    : await wsl.Run(settings.Distro, ListCommand, path, settings.ShowHidden);
                if (closing) return false;
                if (trash) ShowTrashDirectory(directory, reply);
                else
                {
                    SetTrashVisible(false);
                    ShowEntries(reply);
                }
                CompleteNavigation(trash ? path : reply.Path, historyStep, (reply.Entries ?? new Entry[0]).Length);
                return true;
            }
            catch (Exception ex) { Report(ex); return false; }
            finally { busy = false; }
        }

        private void CompleteNavigation(string path, int historyStep, int count)
        {
            if (historyStep < 0) history.CommitBack();
            else if (historyStep > 0) history.CommitForward();
            else history.Record(path);
            UpdateHistoryButtons();
            Persist();
            Notify(count + L10n.T("ui.items"));
        }

        private void UpdateHistoryButtons()
        {
            backButton.IsEnabled = history.BackTarget != null;
            forwardButton.IsEnabled = history.ForwardTarget != null;
        }

        private async Task HistoryNavigate(bool forward)
        {
            string target = forward ? history.ForwardTarget : history.BackTarget;
            if (target != null) await Navigate(target, forward ? 1 : -1);
        }
        private async Task Up()
        {
            string path = (currentFolder ?? "/").TrimEnd('/'); int slash = path.LastIndexOf('/');
            await Navigate(slash <= 0 ? "/" : path.Substring(0, slash));
        }
        private Task<bool> Home() { return Navigate(settings.Folder); }
        private async Task Configure()
        {
            if (busy || opening || dragging) return;
            var dialog = new ConfigForm(settings.Distro, settings.Folder, settings.Title, settings.ShowTrashTab != false,
                settings.LinuxUser, settings.ShowDistributionIcon);
            Dialogs.PlaceDialog(dialog, this);
            if (dialog.ShowDialog() != true) return;
            busy = true; Notify(L10n.T("ui.checking_the_folder"), false);
            try
            {
                var selected = new WslClient(backendPath, dialog.LinuxUser);
                Reply info = await selected.Run(dialog.Distro, "info", null);
                Reply reply = await selected.Run(dialog.Distro, ListCommand, dialog.Folder, settings.ShowHidden);
                if (closing) return;
                ++thumbnailGeneration;
                listedEntries = null;
                wsl = selected;
                settings.LinuxUser = dialog.LinuxUser;
                activeLinuxUser = info.User;
                settings.Distro = dialog.Distro; settings.Title = dialog.BoxTitle; settings.Folder = reply.Path;
                settings.ShowDistributionIcon = dialog.ShowDistributionIcon;
                LoadDistributionIcon(info.DistributionIcon);
                settings.ShowTrashTab = dialog.ShowTrashTab;
                trashTab.Visibility = dialog.ShowTrashTab ? Visibility.Visible : Visibility.Collapsed;
                wsl.PrepareOpen(settings.Distro);
                initialized = true; SetTrashVisible(false); ShowEntries(reply); history.Reset(reply.Path); UpdateHistoryButtons(); Persist(); Notify(models.Count + L10n.T("ui.items"));
            }
            catch (Exception ex) { Report(ex); }
            finally { busy = false; }
        }
        private async Task ActivateItem(FileModel model)
        {
            if (busy) return;
            if (model.Entry.IsDirectory)
            {
                if (model.Entry.TrashId != null) await NavigateTrash(model.Entry.TrashId);
                else await Navigate(model.Path);
            }
            else await OpenItems(new[] { model });
        }
        private Task OpenSelected() { return OpenItems(list.SelectedItems.Cast<FileModel>().ToArray()); }
        private async Task OpenItems(FileModel[] selected)
        {
            if (busy || opening || selected.Length == 0) return;
            opening = true; Notify(L10n.T("ui.waiting_for_the_linux_default_app"), false);
            try
            {
                string application = L10n.T("ui.linux_default_application"), inputWarning = null;
                foreach (FileModel model in selected)
                {
                    Reply reply = await OpenWithX11Retry(useX11 => model.Entry.TrashId == null
                        ? wsl.OpenWith(settings.Distro, model.Path, null, false, useX11)
                        : wsl.OpenTrashed(settings.Distro, model.Entry.TrashId, useX11));
                    if (reply == null) return;
                    if (!reply.Ok) throw new IOException(L10n.T("ui.the_linux_default_app_did_not_acknowledge_the_request"));
                    if (!String.IsNullOrEmpty(reply.Application)) application = reply.Application;
                    if (!String.IsNullOrEmpty(reply.InputMethodWarning)) inputWarning = reply.InputMethodWarning;
                }
                Notify(application + L10n.T("ui.accepted_the_open_request") + (String.IsNullOrEmpty(inputWarning) ? "" : " " + inputWarning));
            }
            catch (Exception ex) { Report(ex); }
            finally { opening = false; }
        }
        private async void OnKey(object sender, KeyEventArgs e)
        {
            if (!IsActive) return;
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (FileKeyRouting.DeferToFocusedControl(Keyboard.FocusedElement is TextBoxBase,
                Keyboard.FocusedElement is ButtonBase, Collapsed, key, Keyboard.Modifiers)) return;
            bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
            bool alt = (Keyboard.Modifiers & ModifierKeys.Alt) != 0;
            bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
            var view = showingTrash ? trashList : list;
            if (alt && (key == Key.Left || key == Key.Right)) await HistoryNavigate(key == Key.Right);
            else if (alt && key == Key.Home) await Home();
            else if ((alt && key == Key.Up) || key == Key.Back)
            {
                if (showingTrash) await UpTrash();
                else await Up();
            }
            else if (ctrl && shift && key == Key.R) RestoreWindow();
            else if (key == Key.F5 || (ctrl && key == Key.R)) await RefreshFolder(true);
            else if (ctrl && !shift && key == Key.N) NewBox();
            else if (ctrl && key == Key.L) await Configure();
            else if (ctrl && key == Key.D1) SetView("icons");
            else if (ctrl && key == Key.D2) SetView("list");
            else if (ctrl && key == Key.A) view.SelectAll();
            else if (key == Key.Escape) view.UnselectAll();
            else if (key == Key.Enter && view.SelectedItems.Count == 1) await ActivateItem((FileModel)view.SelectedItem);
            else if (key == Key.Apps || (shift && key == Key.F10))
            {
                if (Collapsed) ShowBoxMenu(this);
                else if (showingTrash)
                {
                    trashList.ContextMenu.PlacementTarget = trashList;
                    trashList.ContextMenu.Placement = PlacementMode.Center;
                    trashList.ContextMenu.IsOpen = true;
                }
                else await NativeContextMenu(list.PointToScreen(new Point(20, 20)));
            }
            else if (showingTrash)
            {
                if (key != Key.Delete || ctrl || alt) return;
                await ChangeTrashSelection(true);
            }
            else if (key == Key.Delete && !ctrl && !alt) await DeleteSelected(shift);
            else if (key == Key.F2 && !ctrl && !alt) await RenameSelected();
            else if (ctrl && shift && key == Key.N) await NewFolder();
            else if (ctrl && key == Key.H) await ToggleHidden();
            else if (ctrl && key == Key.C) { e.Handled = true; await CopySelected(false); }
            else if (ctrl && key == Key.X) { e.Handled = true; await CopySelected(true); }
            else if (ctrl && key == Key.V) await Paste();
            else return;
            e.Handled = true;
        }
        private async Task<Reply> OpenWithX11Retry(Func<bool, Task<Reply>> open)
        {
            try { return await open(false); }
            catch (ApplicationStartupException ex)
            {
                if (closing) return null;
                Notify(L10n.T("ui.operation_failed") + ex.Message);
                if (MessageBox.Show(this, ex.Message + "\n\n" + L10n.T("ui.retry_with_x11"),
                    "WSLBox", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
                    return null;
            }
            Notify(L10n.T("ui.retrying_with_x11"), false);
            return await open(true);
        }

        private async Task OpenWithSelected()
        {
            if (busy || opening || !initialized || IsContextMenuOpen || list.SelectedItems.Count != 1) return;
            FileModel model = (FileModel)list.SelectedItem;
            opening = true;
            try
            {
                var dialog = new OpenWithDialog(this, wsl, settings.Distro, model.Path);
                if (dialog.ShowDialog() != true) return;
                Notify(L10n.T("ui.opening_with_the_selected_linux_app"), false);
                Reply reply = await OpenWithX11Retry(useX11 =>
                    wsl.OpenWith(settings.Distro, model.Path, dialog.ApplicationId, !useX11 && dialog.SetDefault, useX11));
                if (reply == null) return;
                if (!reply.Ok) throw new IOException(L10n.T("ui.the_linux_app_did_not_acknowledge_the_request"));
                Notify((reply.Application ?? L10n.T("ui.linux_application")) + L10n.T("ui.accepted_the_open_request") + (String.IsNullOrEmpty(reply.InputMethodWarning) ? "" : " " + reply.InputMethodWarning));
            }
            catch (Exception ex) { Report(ex); }
            finally { opening = false; }
        }
        private async Task DeleteSelected(bool permanent)
        {
            if (busy || opening || !initialized || IsContextMenuOpen) return;
            FileModel[] selected = list.SelectedItems.Cast<FileModel>().ToArray();
            if (selected.Length == 0) return;
            string action = permanent ? L10n.T("ui.permanently_delete") : L10n.T("ui.move_to_linux_trash");
            string question = permanent
                ? L10n.T("ui.permanently_delete_b7df60") + selected.Length + L10n.T("ui.selected_item_s_these_items_will_not_go_to_trash")
                : L10n.T("ui.move") + selected.Length + L10n.T("ui.selected_item_s_to_linux_trash_you_can_restore_them_with_a_linux");
            if (MessageBox.Show(this, question, action, MessageBoxButton.YesNo,
                permanent ? MessageBoxImage.Warning : MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            busy = true; int completed = 0; var failures = new List<FileFailure>();
            Notify(L10n.T("ui.working") + action + "…", false);
            try
            {
                foreach (string[] batch in FileActions.Batches(selected.Select(m => m.Path).ToArray()))
                {
                    Reply reply = await wsl.Run(settings.Distro, permanent ? "delete-permanently" : "trash", Json.Write(new FileRequest { Paths = batch }));
                    completed += reply.Completed;
                    if (reply.Failures != null) failures.AddRange(reply.Failures);
                }
                if (failures.Count > 0)
                    throw new IOException(completed + L10n.T("ui.item_s_completed") + failures.Count + L10n.T("ui.item_s_failed") +
                        String.Join("\n", failures.Take(6).Select(f => f.Path + "：" + f.Error)) +
                        (permanent ? "" : L10n.T("ui.items_that_could_not_be_trashed_will_not_be_permanently_deleted_")));
                Notify(L10n.F(permanent ? "files.deleted_count" : "files.trashed_count", completed));
            }
            catch (Exception ex) { Report(ex); }
            finally { busy = false; }
            await RefreshFolder(false);
        }
        private Task RenameSelected()
        {
            if (busy || opening || !initialized || IsContextMenuOpen || list.SelectedItems.Count != 1 || renameEditor != null) return Done();
            FileModel model = (FileModel)list.SelectedItem;
            list.ScrollIntoView(model); list.UpdateLayout();
            var container = list.ItemContainerGenerator.ContainerFromItem(model) as ListBoxItem;
            TextBlock label = FindFileLabel(container);
            if (label == null) return Done();
            string renamed = null;
            InlineRename editor = null;
            editor = new InlineRename(label, model.Entry.Name, model.Entry.IsDirectory, settings.ViewMode == "icons", async name => {
                if (busy || closing) return L10n.T("ui.another_operation_is_in_progress_try_confirming_again_shortly");
                busy = true;
                try
                {
                    Reply reply = await wsl.Run(settings.Distro, "rename", Json.Write(new FileRequest { Path = model.Path, Name = name }));
                    if (!reply.Ok) return L10n.T("ui.rename_did_not_complete");
                    renamed = reply.Path; return null;
                }
                catch (Exception ex) { return ex.Message; }
                finally { busy = false; }
            }, async saved => {
                if (renameEditor == editor) renameEditor = null;
                if (closing) return;
                if (saved)
                {
                    bool selected = list.SelectedItem == model;
                    await RefreshFolder(true);
                    FileModel result = selected ? models.FirstOrDefault(m => m.Path == renamed) : null;
                    if (result != null) { list.SelectedItem = result; list.ScrollIntoView(result); }
                }
                if (editor.RestoreFocus && IsActive) list.Focus();
            });
            if (settings.WindowLayer == "bottom" && !IsActive) Activate();
            renameEditor = editor; dragOrigin = null; editor.Show(); return Done();
        }
        private static TextBlock FindFileLabel(DependencyObject root)
        {
            if (root == null) return null;
            var text = root as TextBlock;
            if (text != null && text.Name == "FileName") return text;
            for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
            {
                TextBlock found = FindFileLabel(VisualTreeHelper.GetChild(root, index));
                if (found != null) return found;
            }
            return null;
        }
        private async Task NewFolder()
        {
            if (showingTrash) return;
            if (busy || opening || !initialized || IsContextMenuOpen) return;
            string name = Dialogs.FileName(this, L10n.T("ui.new_folder"), L10n.T("ui.new_folder"), true);
            if (name != null) await NamedFileAction("mkdir", currentFolder, name);
        }
        private async Task NamedFileAction(string command, string path, string name)
        {
            busy = true;
            try
            {
                Reply reply = await wsl.Run(settings.Distro, command, Json.Write(new FileRequest { Path = path, Name = name }));
                if (!reply.Ok) throw new IOException(L10n.T("ui.the_file_operation_did_not_complete"));
                busy = false; await RefreshFolder(true);
                FileModel result = models.FirstOrDefault(m => m.Path == reply.Path);
                if (result != null) { list.SelectedItem = result; list.ScrollIntoView(result); }
            }
            catch (Exception ex) { Report(ex); }
            finally { busy = false; }
        }
        private async Task OpenTrash()
        {
            if (busy || opening || !initialized) return;
            opening = true;
            try { await wsl.Run(settings.Distro, "open-trash", null); }
            catch (Exception ex) { Report(ex); }
            finally { opening = false; }
        }
        private string ShellPath(string linuxPath) { return Paths.ShellPath(settings.Distro, linuxPath, folderLocation); }

        private string[] NormalizeShellPaths(string[] paths)
        {
            return paths == null ? null : paths.Select(path => Paths.NormalizeShellPath(settings.Distro, path, folderLocation)).ToArray();
        }

        private string[] SelectedPaths()
        {
            FileModel[] selected = list.SelectedItems.Cast<FileModel>().ToArray();
            if (selected.Any(m => m.Entry.IsLink)) throw new IOException(L10n.T("ui.transfer_symbolic_links_within_linux_to_preserve_their_semantics"));
            return selected.Select(m => ShellPath(m.Path)).ToArray();
        }
        private static DragDropEffects DropEffect(DragDropKeyStates keys, DragDropEffects allowed)
        {
            bool shift = (keys & DragDropKeyStates.ShiftKey) != 0, ctrl = (keys & DragDropKeyStates.ControlKey) != 0;
            if (shift && ctrl) return DragDropEffects.None;
            DragDropEffects effect = shift ? DragDropEffects.Move : DragDropEffects.Copy;
            return (allowed & effect) != 0 ? effect : DragDropEffects.None;
        }
        private DragDropEffects ResolveDrop(DragEventArgs e, out string[] paths, out string target, out FileModel folder)
        {
            paths = null;
            target = currentFolder;
            folder = null;
            if (busy || dropInProgress || closing || !initialized) return DragDropEffects.None;
            DragDropEffects effect = DropEffect(e.KeyStates, e.AllowedEffects);
            if (effect == DragDropEffects.None) return effect;
            try
            {
                if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return DragDropEffects.None;
                paths = e.Data.GetData(DataFormats.FileDrop) as string[];
            }
            catch (System.Runtime.InteropServices.ExternalException) { return DragDropEffects.None; }

            target = DropTarget(e.GetPosition(list), out folder);
            return Paths.CanDrop(NormalizeShellPaths(paths), ShellPath(target), effect == DragDropEffects.Move)
                ? effect : DragDropEffects.None;
        }
        private string DropTarget(Point position, out FileModel folder)
        {
            var item = Ancestor<ListBoxItem>(list.InputHitTest(position) as DependencyObject);
            FileModel model = item == null ? null : item.DataContext as FileModel;
            folder = model != null && model.Entry.IsDirectory && !model.Entry.IsLink ? model : null;
            return folder == null ? currentFolder : folder.Path;
        }
        private void HighlightDropFolder(FileModel folder)
        {
            if (ReferenceEquals(highlightedDropFolder, folder)) return;
            if (highlightedDropFolder != null) highlightedDropFolder.IsDropTarget = false;
            highlightedDropFolder = folder;
            if (folder != null) folder.IsDropTarget = true;
        }
        private void ShowDropPreview(DragDropEffects effect, string[] paths, string target = null)
        {
            string message;
            if (effect == DragDropEffects.None || paths == null || paths.Length == 0)
                message = L10n.T("ui.drag_unavailable");
            else
            {
                string file = System.IO.Path.GetFileName(paths[0].TrimEnd('\\', '/'));
                string items = paths.Length == 1 ? file : L10n.F("ui.drag_multiple_items", file, paths.Length - 1);
                if (effect == DragDropEffects.Copy) message = L10n.F("ui.drag_copy_items", items);
                else if (effect == DragDropEffects.Move) message = L10n.F("ui.drag_move_items", items);
                else if (effect == DragDropEffects.Link) message = L10n.F("ui.drag_link_items", items);
                else message = L10n.T("ui.drag_unavailable");
                if (target != null) message = L10n.F("ui.drag_destination", message, target);
            }
            if (!dropPreviewVisible || status.Text != message) Notify(message, false);
            dropPreviewVisible = true;
        }

        private bool dropPreviewVisible;

        private void ClearDropPreview()
        {
            if (dropInProgress) return;
            HighlightDropFolder(null);
            if (dropPreviewVisible) status.Visibility = Visibility.Collapsed;
            showingDropPreview = dropPreviewVisible = false;
        }
        private async Task<bool> Transfer(string[] sources, string target, bool move)
        {
            if (busy || !initialized) return false;
            string destination = ShellPath(target);
            busy = true; Notify(move ? L10n.T("ui.moving_check_the_windows_file_operation_dialog") : L10n.T("ui.copying_check_the_windows_file_operation_dialog"), false);
            bool complete = false;
            Exception error = null;
            try { complete = await ShellTransfer.Run(new WindowInteropHelper(this).Handle, NormalizeShellPaths(sources), destination, move); }
            catch (Exception ex) { error = ex; }
            finally { busy = false; }
            await RefreshFolder(false);
            if (error != null) Report(error);
            else Notify(L10n.T(complete ? (move ? "ui.transfer_moved" : "ui.transfer_copied") : "ui.transfer_stopped"));
            return complete;
        }
        private async Task CopySelected(bool move)
        {
            if (busy || !initialized) return;
            try
            {
                string[] paths = SelectedPaths();
                if (paths.Length == 0) return;
                await WriteClipboard(() => ShellContextMenu.CopyToClipboard(this, paths, move),
                    (move ? L10n.T("ui.cut") : L10n.T("ui.copied")) + paths.Length + L10n.T("ui.items_95de7c"));
            }
            catch (Exception ex) { Report(ex); }
        }
        private Task CopyLinuxPaths(IEnumerable<string> paths)
        {
            string text = String.Join(Environment.NewLine, paths.Where(path => !String.IsNullOrEmpty(path)));
            return text.Length == 0 ? Done() : WriteClipboard(() => Clipboard.SetText(text), L10n.T("ui.linux_path_copied"));
        }

        private async Task WriteClipboard(Action write, string success)
        {
            int version = ++clipboardWriteVersion;
            const int attempts = 4;
            for (int attempt = 1; attempt <= attempts && version == clipboardWriteVersion && !closing; attempt++)
            {
                try
                {
                    write();
                    Notify(success, showInCaption: false);
                    return;
                }
                catch (System.Runtime.InteropServices.ExternalException ex)
                {
                    if (ex.HResult != ClipboardCannotOpen) throw;
                    if (attempt == attempts)
                    {
                        Notify(L10n.T("ui.clipboard_busy"));
                        return;
                    }
                }
                await Task.Delay(60);
            }
        }
        private async Task Paste()
        {
            if (busy || !initialized) return;
            try
            {
                IDataObject data = Clipboard.GetDataObject();
                if (data == null || !data.GetDataPresent(DataFormats.FileDrop)) return;
                string[] paths = data.GetData(DataFormats.FileDrop) as string[]; if (paths == null || paths.Length == 0) return;
                var stream = data.GetData("Preferred DropEffect") as MemoryStream;
                byte[] effect = stream == null ? new byte[0] : stream.ToArray();
                bool move = effect.Length >= 4 && (BitConverter.ToInt32(effect, 0) & 2) != 0;
                await Transfer(paths, currentFolder, move);
            }
            catch (Exception ex) { Report(ex); }
        }
        private async Task RevealTrashFolder()
        {
            if (busy || !initialized || closing) return;
            WslClient client = wsl;
            string distro = settings.Distro;
            try
            {
                string directory = trashDirectory;
                Reply reply = await client.Run(distro, "trash-folder", directory);
                if (!closing && showingTrash && client == wsl && directory == trashDirectory)
                    Process.Start("explorer.exe", Paths.Quote(Paths.ShellPath(distro, reply.Path, reply)));
            }
            catch (Exception ex) { if (!closing && showingTrash && client == wsl) Report(ex); }
        }
        private static string SelectedTerminalFolder(FileModel[] selected)
        {
            return selected.Length == 1 && selected[0].Entry.IsDirectory ? selected[0].Path : null;
        }

        private void OpenTerminal(string folder = null)
        {
            folder = folder ?? currentFolder;
            if (!initialized || closing || showingTrash || String.IsNullOrEmpty(folder)) return;
            string arguments = WslClient.LaunchOptions(settings.Distro, settings.LinuxUser)
                + "--cd " + Paths.Quote(folder);
            try
            {
                using (Process.Start(new ProcessStartInfo("wsl.exe", arguments) { UseShellExecute = true })) { }
            }
            catch (Exception ex) { Report(ex); }
        }

        private void Reveal()
        {
            if (!initialized) return;
            try { Process.Start("explorer.exe", Paths.Quote(ShellPath(currentFolder))); }
            catch (Exception ex) { Report(ex); }
        }
        internal void PrepareForClose()
        {
            if (closing) return;
            if (workspace == null) RememberBounds();
            closing = true;
            ++thumbnailGeneration;
            refreshTimer.Stop(); noticeTimer.Stop(); hoverTimer.Stop(); thumbnailTimer.Stop(); captionCopyTimer.Stop();
            captionPending = captionMoving = captionCopyPressed = false; captionSnap = PointerSnap.None;
            WindowEffects.DisableTransitions(this);
            WindowEffects.HideForClose(this);
            // Dispose the overlay before the owner is destroyed. A cached full-screen
            // preview must not remain visible during the owner's teardown/animation.
            if (snapPreview != null)
            {
                SnapPreview preview = snapPreview; snapPreview = null;
                preview.Clear(); preview.Close();
            }
            if (renameEditor != null) renameEditor.Cancel();
        }
        private void OnClosing(object sender, CancelEventArgs e)
        {
            if (closing) return;
            if (!CanClose) { e.Cancel = true; Notify(L10n.T("ui.wait_for_the_file_operation_to_finish_before_closing")); return; }
            PrepareForClose();
        }
    }
}
