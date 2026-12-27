// uncomment line below to use XNA's Z-order functions
// #define UseXNAZorder

// uncomment line below to show FPS counter
// #define FPS_TEST


using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;

using HaCreator.Collections;
using HaCreator.MapEditor.Input;
using HaCreator.MapEditor.Instance;
using HaCreator.MapEditor.Preview;
using HaCreator.MapEditor.Text;
using HaCreator.MapSimulator;
using HaCreator.MapSimulator.Entities;
using HaCreator.MapSimulator.Pools;
using HaSharedLibrary.Render;
using HaSharedLibrary.Render.DX;
using HaSharedLibrary.Util;
using MapleLib.WzLib;
using MapleLib.WzLib.WzProperties;
using MapleLib.WzLib.WzStructure.Data;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Spine;
using Color = Microsoft.Xna.Framework.Color;
using Point = Microsoft.Xna.Framework.Point;
using Rectangle = Microsoft.Xna.Framework.Rectangle;
using SpriteBatch = Microsoft.Xna.Framework.Graphics.SpriteBatch;



namespace HaCreator.MapEditor
{
    public partial class MultiBoard : UserControl
    {
        private GraphicsDevice DxDevice;
        private Microsoft.Xna.Framework.Graphics.SpriteBatch sprite;
        private readonly PresentationParameters pParams = new PresentationParameters();
        private Microsoft.Xna.Framework.Graphics.Texture2D pixel;

        private FontEngine fontEngine;
        private Thread renderer;
        private volatile bool needsReset = false;
        private volatile bool stopRenderer;
        private readonly IntPtr dxHandle;
        private readonly UserObjectsManager userObjs;
        private Scheduler scheduler;

        // The map editor shares the GPU and process with WPF. Static maps are rendered only when
        // invalidated. Moving backgrounds and Spine previews are capped at 30 FPS; ordinary WZ
        // animations wake at the delay declared by their current frame.
        private const int TargetEditorFrameRate = 30;
        private const int InactiveRenderSleepMilliseconds = 100;
        private static readonly long TargetFrameDurationTicks =
            Math.Max(1, Stopwatch.Frequency / TargetEditorFrameRate);
        private readonly AutoResetEvent renderRequested = new AutoResetEvent(false);
        private long nextPreviewFrameTimestamp = long.MaxValue;
        private long currentFrameStartTimestamp;

        private readonly TexturePool previewTexturePool = new TexturePool();
        private readonly Dictionary<BoardItem, PreviewDrawableEntry> previewDrawables = new Dictionary<BoardItem, PreviewDrawableEntry>();
        private readonly Dictionary<BoardItem, int> nonLivePreviewItems = new Dictionary<BoardItem, int>();
        private readonly Stopwatch previewClock = Stopwatch.StartNew();
        private TimeSpan previousPreviewTime;
        private SkeletonMeshRenderer previewSkeletonRenderer;
        private GameTime previewGameTime = new GameTime();

        private sealed class PreviewDrawableEntry
        {
            public PreviewDrawableEntry(BaseDXDrawableItem drawable, int stateHash)
            {
                Drawable = drawable;
                StateHash = stateHash;
            }

            public BaseDXDrawableItem Drawable { get; }
            public int StateHash { get; }
        }

        // UI
        private readonly List<Board> boards = new List<Board>();
        private Board selectedBoard = null;
        private HaCreatorStateManager _HaCreatorStateManager = null;
        public HaCreatorStateManager HaCreatorStateManager
        {
            get { return _HaCreatorStateManager; }
            set
            {
                if (_HaCreatorStateManager != null)
                    throw new Exception("HaCreatorStateManager already set.");
                this._HaCreatorStateManager = value; 
            }
        }

        private volatile System.Windows.WindowState CurrentHostWindowState = System.Windows.WindowState.Normal;
        private volatile bool isHostWindowActive = true;
        private System.Drawing.Size _CurrentDXWindowSize = new System.Drawing.Size();
        public System.Drawing.Size CurrentDXWindowSize
        {
            get { return _CurrentDXWindowSize; }
            private set { }
        }

#if FPS_TEST
        private FPSCounter fpsCounter = new FPSCounter();
#endif


        #region Window
        /// <summary>
        /// Update the state of the host window
        /// </summary>
        /// <param name="CurrentHostWindowState"></param>
        public void UpdateWindowState(System.Windows.WindowState CurrentHostWindowState)
        {
            this.CurrentHostWindowState = CurrentHostWindowState;
            RequestRender();
        }

        public void UpdateWindowActivation(bool isActive)
        {
            isHostWindowActive = isActive;
            RequestRender();
        }

        public void UpdateWindowSize(System.Windows.Size CurrentWindowSize)
        {
            UpdateDxWindowSize(resetDevice: true);
        }

        private void MultiBoard2_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                UpdateDxWindowSize(resetDevice: true);
            }), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        private void DxContainer_Resize(object sender, EventArgs e)
        {
            UpdateDxWindowSize(resetDevice: true);
        }

        private void UpdateDxWindowSize(bool resetDevice)
        {
            System.Drawing.Size newSize = DxContainer.ClientSize;
            if (newSize.Width <= 0 || newSize.Height <= 0)
                return;

            if (_CurrentDXWindowSize == newSize)
                return;

            _CurrentDXWindowSize = newSize;
            if (resetDevice)
            {
                needsReset = true;
            }
            RequestRender();
        }

        #endregion 

        private void RenderLoop()
        {
            PrepareDXDevice();
            pixel = CreatePixel();
            DeviceReady = true;
            bool firstFrame = true;

            while (!Program.AbortThreads && !stopRenderer)
            {
                bool canRender = DeviceReady
                    && isHostWindowActive
                    && CurrentHostWindowState != System.Windows.WindowState.Minimized;
                if (!canRender)
                {
                    renderRequested.WaitOne(InactiveRenderSleepMilliseconds);
                    firstFrame = true;
                    continue;
                }

                if (!firstFrame)
                {
                    int waitMilliseconds = GetRenderWaitMilliseconds(
                        nextPreviewFrameTimestamp,
                        Stopwatch.GetTimestamp());
                    renderRequested.WaitOne(waitMilliseconds);
                    if (Program.AbortThreads || stopRenderer)
                        break;

                    if (!isHostWindowActive
                        || CurrentHostWindowState == System.Windows.WindowState.Minimized)
                        continue;
                }

                firstFrame = false;
                RenderFrame();
#if FPS_TEST
                fpsCounter.Tick();
#endif
            }
        }

        internal static int GetRenderWaitMilliseconds(long deadlineTimestamp, long currentTimestamp)
        {
            if (deadlineTimestamp == long.MaxValue)
                return Timeout.Infinite;

            long remainingTicks = deadlineTimestamp - currentTimestamp;
            if (remainingTicks <= 0)
                return 1;

            return Math.Max(
                1,
                (int)Math.Ceiling(remainingTicks * 1000d / Stopwatch.Frequency));
        }

        #region Initialization
        public MultiBoard()
        {
            InitializeComponent();

            if (!DesignerProperties.GetIsInDesignMode(this)) // stupid errors popping up in design mode 
                winFormDXHolder.Visibility = Visibility.Visible;

            this.dxHandle = DxContainer.Handle;
            this.userObjs = new UserObjectsManager(this);
            this.SizeChanged += MultiBoard2_SizeChanged;
            this.DxContainer.Resize += DxContainer_Resize;
            DxContainer.MouseCaptureChanged += (_, _) =>
            {
                if (!DxContainer.Capture)
                    lock (this) selectedBoard?.Mouse.AutoBrush?.Finish();
            };
        }

        /// <summary>
        /// Starts the multi board along with associated graphics device
        /// </summary>
        public void Start()
        {
            // DeviceReady is also cleared temporarily while MapSimulator owns the GPU. The
            // renderer is still alive in that state, so using DeviceReady as the startup guard
            // can create a second render thread that shares this SpriteBatch.
            if (renderer != null)
                return;

            //if (selectedBoard == null) 
            //    throw new Exception("Cannot start without a selected board");
            Visibility = Visibility.Visible;
            stopRenderer = false;

            UpdateDxWindowSize(resetDevice: false);
            AdjustScrollBars();
            renderer = new Thread(RenderLoop)
            {
                IsBackground = true,
                Name = "HaCreator map renderer",
                Priority = ThreadPriority.BelowNormal
            };
            renderer.Start();

            Dictionary<Action, int> clientList = new Dictionary<Action, int>();
            clientList.Add(delegate
            {
                //if (BackupCheck != null)
                //    BackupCheck.Invoke();
            }, 1000);
            scheduler = new Scheduler(clientList);
        }

        public void Stop()
        {
            if (renderer != null)
            {
                stopRenderer = true;
                renderRequested.Set();
                renderer.Join();
                renderer = null;
            }
            if (scheduler != null)
            {
                scheduler.Dispose();
            }

            ClearPreviewDrawables();
        }

        public static Microsoft.Xna.Framework.Graphics.GraphicsDevice CreateGraphicsDevice(PresentationParameters pParams)
        {
            Microsoft.Xna.Framework.Graphics.GraphicsDevice result;
            try
            {
                result = new Microsoft.Xna.Framework.Graphics.GraphicsDevice(GraphicsAdapter.DefaultAdapter, GraphicsProfile.HiDef, pParams);
            }
            catch (Exception e)
            {
                MessageBox.Show(HaCreator.GUI.Localization.MapEditorText.Format("GraphicsAdapterUnsupported", e.Message, e.StackTrace));
                Environment.Exit(0);
                // This code will never be reached, but VS still requires this path to end
                throw;
            }
            return result;
        }

        private void PrepareDXDevice()
        {
            pParams.BackBufferWidth = Math.Max(_CurrentDXWindowSize.Width, 1);
            pParams.BackBufferHeight = Math.Max(_CurrentDXWindowSize.Height, 1);
            pParams.BackBufferFormat = SurfaceFormat.Color;
            pParams.DepthStencilFormat = DepthFormat.Depth24Stencil8;
            pParams.DeviceWindowHandle = dxHandle;
            pParams.IsFullScreen = false;
            pParams.PresentationInterval = PresentInterval.One;
            DxDevice = CreateGraphicsDevice(pParams);
            fontEngine = new FontEngine(UserSettings.FontName, UserSettings.FontStyle, UserSettings.FontSize, DxDevice);
            sprite = new SpriteBatch(DxDevice);
            previewSkeletonRenderer = new SkeletonMeshRenderer(DxDevice)
            {
                PremultipliedAlpha = false
            };
        }

        #endregion

        #region Methods
        public void OnMinimapStateChanged(Board board, bool hasMm)
        {
            if (MinimapStateChanged != null)
                MinimapStateChanged.Invoke(board, hasMm);
        }

        public void OnBoardRemoved(Board board)
        {
            if (BoardRemoved != null)
                BoardRemoved.Invoke(board, null);
        }

        private Microsoft.Xna.Framework.Graphics.Texture2D CreatePixel()
        {
            System.Drawing.Bitmap bmp = new System.Drawing.Bitmap(1, 1);
            bmp.SetPixel(0, 0, System.Drawing.Color.White);

            return bmp.ToTexture2D(DxDevice);
        }

        /// <summary>
        /// Creates a new board object
        /// </summary>
        /// <param name="mapSize"></param>
        /// <param name="centerPoint"></param>
        /// <param name="menu"></param>
        /// <param name="bIsNewMapDesign">Determines if this board is a new map design or editing an existing map.</param>
        /// <returns></returns>
        public Board CreateBoard(Microsoft.Xna.Framework.Point mapSize, Point centerPoint, System.Windows.Controls.ContextMenu menu, bool bIsNewMapDesign)
        {
            lock (this)
            {
                Board newBoard = new Board(new Point(mapSize.X, mapSize.Y), centerPoint, this, bIsNewMapDesign, menu, ApplicationSettings.theoreticalVisibleTypes, ApplicationSettings.theoreticalEditedTypes);
                boards.Add(newBoard);
                newBoard.CreateMapLayers();
                return newBoard;
            }
        }

        public void DrawLine(SpriteBatch sprite, Vector2 start, Vector2 end, Color color)
        {
            int width = (int)Vector2.Distance(start, end);
            float rotation = (float)Math.Atan2((double)(end.Y - start.Y), (double)(end.X - start.X));
            DrawLine(sprite, start, width, rotation, color);
        }

        public void DrawLine(SpriteBatch sprite, Vector2 start, int width, float rotation, Color color)
        {
            sprite.Draw(pixel, new Rectangle((int)start.X, (int)start.Y, width, UserSettings.LineWidth), null, color, rotation, new Vector2(0f, 0f), SpriteEffects.None, 1f);
        }

        public void DrawRectangle(SpriteBatch sprite, Rectangle rectangle, Color color)
        {
            //clockwise
            Vector2 pt1 = new Vector2(rectangle.Left, rectangle.Top);
            Vector2 pt2 = new Vector2(rectangle.Right, rectangle.Top);
            Vector2 pt3 = new Vector2(rectangle.Right, rectangle.Bottom);
            Vector2 pt4 = new Vector2(rectangle.Left, rectangle.Bottom);

            DrawLine(sprite, pt1, pt2, color);
            DrawLine(sprite, pt2, pt3, color);
            DrawLine(sprite, pt3, pt4, color);
            DrawLine(sprite, pt4, pt1, color);
        }

        public void FillRectangle(SpriteBatch sprite, Rectangle rectangle, Color color)
        {
            sprite.Draw(pixel, rectangle, color);
        }

        public void DrawDot(SpriteBatch sprite, int x, int y, Color color, int dotSize)
        {
            int dotW = UserSettings.DotWidth * dotSize;
            FillRectangle(sprite, new Rectangle(x - dotW, y - dotW, dotW * 2, dotW * 2), color);
        }

        /// <summary>
        /// On render per frame update
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void RenderFrame()
        {
            if (!simulatorRenderGate.TryEnterFrame())
                return;
            try
            {
                RenderFrameCore();
            }
            finally
            {
                simulatorRenderGate.ExitFrame();
            }
        }

        private readonly Simulation.RenderQuiescenceGate simulatorRenderGate = new();

        public System.Threading.Tasks.Task PauseRenderingForSimulatorAsync()
        {
            DeviceReady = false;
            return simulatorRenderGate.PauseAsync();
        }

        public void RestoreRenderingAfterSimulator(bool wasDeviceReady)
        {
            simulatorRenderGate.Resume();
            DeviceReady = wasDeviceReady;
        }

        private void RenderFrameCore()
        {
            currentFrameStartTimestamp = Stopwatch.GetTimestamp();
            nextPreviewFrameTimestamp = long.MaxValue;

            if (needsReset)
            {
                needsReset = false;

                this.Dispatcher.Invoke((Action)delegate
                {
                    AdjustScrollBars();
                });
                ResetDevice();
            }
            DxDevice.Clear(ClearOptions.Target, Color.White, 1.0f, 0); // Clear the window to black

            TimeSpan previewTime = previewClock.Elapsed;
            TimeSpan previewElapsed = previewTime - previousPreviewTime;
            previousPreviewTime = previewTime;
            previewGameTime = selectedBoard?.AdvanceLivePreviewTime(previewElapsed) ?? new GameTime();

            float zoom = selectedBoard?.Zoom ?? 1.0f;

            // Render backgrounds first without zoom transform so they stay at fixed screen position
            if (selectedBoard != null)
            {
                previewSkeletonRenderer.Effect.World = Matrix.Identity;
                sprite.Begin(SpriteSortMode.Immediate, BlendState.NonPremultiplied);
                try
                {
                    lock (this)
                    {
                        if (selectedBoard != null)
                        {
                            selectedBoard.RenderBackgrounds(sprite);
                        }
                    }
                }
                finally
                {
                    sprite.End();
                }
            }

#if UseXNAZorder
            sprite.Begin(SpriteBlendMode.AlphaBlend, SpriteSortMode.FrontToBack, SaveStateMode.None);
#else
            previewSkeletonRenderer.Effect.World = Matrix.CreateScale(zoom);
            sprite.Begin(SpriteSortMode.Immediate, BlendState.NonPremultiplied, null, null, null, null, Matrix.CreateScale(zoom));
#endif

            try
            {
                if (selectedBoard != null) // No map selected to draw on
                {
                    lock (this)
                    {
                        if (selectedBoard != null) // check again
                        {
                            selectedBoard.RenderBoard(sprite);
                            if (selectedBoard.MapSize.X < _CurrentDXWindowSize.Width)
                            {
                                DrawLine(sprite, new Vector2(MapSize.X, 0), new Vector2(MapSize.X, _CurrentDXWindowSize.Height), Color.Black);
                            }
                            if (selectedBoard.MapSize.Y < _CurrentDXWindowSize.Height)
                            {
                                DrawLine(sprite, new Vector2(0, MapSize.Y), new Vector2(_CurrentDXWindowSize.Width, MapSize.Y), Color.Black);
                            }
                        }
                    }
                }
#if FPS_TEST
                fontEngine.DrawString(sprite, new System.Drawing.Point(), Color.Black, fpsCounter.Frames.ToString(), 1000);
#endif
            }
            finally
            {
                sprite.End();
            }

            // Render front backgrounds without zoom transform (after other items but before minimap)
            if (selectedBoard != null)
            {
                previewSkeletonRenderer.Effect.World = Matrix.Identity;
                sprite.Begin(SpriteSortMode.Immediate, BlendState.NonPremultiplied);
                try
                {
                    lock (this)
                    {
                        if (selectedBoard != null)
                        {
                            selectedBoard.RenderFrontBackgrounds(sprite);
                        }
                    }
                }
                finally
                {
                    sprite.End();
                }
            }

            // Render minimap as a UI overlay (without zoom transform so it stays at fixed screen size)
            if (selectedBoard != null)
            {
                sprite.Begin(SpriteSortMode.Immediate, BlendState.NonPremultiplied);
                try
                {
                    lock (this)
                    {
                        if (selectedBoard != null)
                        {
                            selectedBoard.RenderMinimap(sprite);
                        }
                    }
                }
                finally
                {
                    sprite.End();
                }
            }
            try
            {
                DxDevice.Present();
            }
            catch (DeviceLostException)
            {
            }
            catch (DeviceNotResetException)
            {
                needsReset = true;
            }

        }

        internal bool DrawLivePreview(
            BoardItem item,
            SpriteBatch sprite,
            Color color,
            int xShift,
            int yShift,
            int hScroll,
            int vScroll,
            Point centerPoint)
        {
            if (!ApplicationSettings.AnimateMapObjectPreviews || item?.BaseInfo == null)
            {
                return false;
            }

            int stateHash = GetPreviewStateHash(item);
            if (nonLivePreviewItems.TryGetValue(item, out int nonLivePreviewStateHash))
            {
                if (nonLivePreviewStateHash == stateHash)
                    return false;

                nonLivePreviewItems.Remove(item);
            }

            if (!previewDrawables.TryGetValue(item, out PreviewDrawableEntry entry) || entry.StateHash != stateHash)
            {
                WzImageProperty source = GetPreviewSource(item);
                if (!CanUseLivePreview(source, item))
                {
                    nonLivePreviewItems[item] = stateHash;
                    return false;
                }

                List<WzObject> usedProperties = new List<WzObject>();
                try
                {
                    BaseDXDrawableItem createdDrawable = CreatePreviewDrawable(item, source, ref usedProperties);
                    if (createdDrawable == null)
                    {
                        nonLivePreviewItems[item] = stateHash;
                        return false;
                    }

                    entry = new PreviewDrawableEntry(createdDrawable, stateHash);
                    previewDrawables[item] = entry;
                }
                catch (Exception)
                {
                    nonLivePreviewItems[item] = stateHash;
                    return false;
                }
                finally
                {
                    ClearWzRenderTags(usedProperties);
                }
            }

            BaseDXDrawableItem drawable = entry.Drawable;
            GameTime livePreviewGameTime = item.Board?.LivePreviewGameTime ?? previewGameTime;
            int tickCount = (int)(livePreviewGameTime.TotalGameTime.TotalMilliseconds % int.MaxValue);
            RenderParameters renderParameters = CreatePreviewRenderParameters();
            if (drawable is BackgroundItem backgroundDrawable)
            {
                backgroundDrawable.DrawPreview(sprite, previewSkeletonRenderer, livePreviewGameTime,
                    hScroll, vScroll, centerPoint.X, centerPoint.Y,
                    renderParameters,
                    tickCount,
                    color);
            }
            else if (drawable is EditorPreviewDrawable previewDrawable)
            {
                previewDrawable.DrawPreview(sprite, previewSkeletonRenderer, livePreviewGameTime, tickCount, item.X + xShift, item.Y + yShift, color);
            }
            else
            {
                drawable.Draw(sprite, previewSkeletonRenderer, livePreviewGameTime,
                    hScroll, vScroll, centerPoint.X, centerPoint.Y,
                    null,
                    renderParameters,
                    tickCount);
            }

            ScheduleNextPreviewFrame(item, drawable, tickCount);

            return true;
        }

        private void ScheduleNextPreviewFrame(BoardItem item, BaseDXDrawableItem drawable, int tickCount)
        {
            int delayMilliseconds;
            bool continuouslyMoving = drawable.LastFrameDrawn?.Texture == null
                || item is BackgroundInstance background && IsMovingBackground(background.type);
            if (continuouslyMoving)
            {
                long continuousDeadline = currentFrameStartTimestamp + TargetFrameDurationTicks;
                if (continuousDeadline < nextPreviewFrameTimestamp)
                    nextPreviewFrameTimestamp = continuousDeadline;
                return;
            }

            if (!drawable.IsAnimationRunning)
                return;

            delayMilliseconds = Math.Max(
                1,
                drawable.GetCurrentAnimationFrameDelay(tickCount)
                    - drawable.GetCurrentAnimationFrameElapsed(tickCount));
            long animationDeadline = Stopwatch.GetTimestamp()
                + Math.Max(1, (long)Math.Ceiling(delayMilliseconds * Stopwatch.Frequency / 1000d));
            if (animationDeadline < nextPreviewFrameTimestamp)
                nextPreviewFrameTimestamp = animationDeadline;
        }

        private static bool IsMovingBackground(BackgroundType type)
        {
            return type == BackgroundType.HorizontalMoving
                || type == BackgroundType.VerticalMoving
                || type == BackgroundType.HorizontalMovingHVTiling
                || type == BackgroundType.VerticalMovingHVTiling;
        }

        public void RequestRender()
        {
            renderRequested.Set();
        }

        private RenderParameters CreatePreviewRenderParameters()
        {
            return new RenderParameters(
                Math.Max(_CurrentDXWindowSize.Width, 1),
                Math.Max(_CurrentDXWindowSize.Height, 1),
                1f,
                UserSettings.SimulateResolution);
        }

        private BaseDXDrawableItem CreatePreviewDrawable(BoardItem item, WzImageProperty source, ref List<WzObject> usedProperties)
        {
            if (item is BackgroundInstance background)
                return EditorBackgroundPreviewLoader.CreateBackgroundFromProperty(previewTexturePool, source, background, DxDevice, ref usedProperties, background.Flip);

            List<IDXObject> frames = MapSimulatorLoader.LoadFrames(previewTexturePool, source, 0, 0, DxDevice, ref usedProperties);
            if (frames.Count == 0 || (frames.Count == 1 && frames[0].Texture != null))
                return null;

            return new EditorPreviewDrawable(frames, item.IsFlipped());
        }

        private static int GetPreviewStateHash(BoardItem item)
        {
            unchecked
            {
                int hash = 17;
                hash = hash * 31 + item.IsFlipped().GetHashCode();

                if (item is BackgroundInstance background)
                {
                    hash = hash * 31 + background.BaseX;
                    hash = hash * 31 + background.BaseY;
                    hash = hash * 31 + background.cx;
                    hash = hash * 31 + background.cy;
                    hash = hash * 31 + background.rx;
                    hash = hash * 31 + background.ry;
                    hash = hash * 31 + (int)background.type;
                    hash = hash * 31 + background.a;
                    hash = hash * 31 + background.screenMode;
                    hash = hash * 31 + (background.SpineAni?.GetHashCode() ?? 0);
                }

                return hash;
            }
        }

        private static WzImageProperty GetPreviewSource(BoardItem item)
        {
            if (item is PortalInstance portal)
                return GetPortalPreviewSource(portal);

            switch (item.BaseInfo)
            {
                case Info.BackgroundInfo backgroundInfo:
                    return backgroundInfo.WzImageProperty;
                case Info.MobInfo mobInfo:
                    return (WzImageProperty)(mobInfo.LinkedWzImage?["stand"] ?? mobInfo.LinkedWzImage?["fly"]);
                case Info.NpcInfo npcInfo:
                    return (WzImageProperty)npcInfo.LinkedWzImage?["stand"];
                case Info.ReactorInfo reactorInfo:
                    return (WzImageProperty)reactorInfo.LinkedWzImage?["0"]?["0"];
                default:
                    return item.BaseInfo.ParentObject as WzImageProperty;
            }
        }

        private static WzImageProperty GetPortalPreviewSource(PortalInstance portal)
        {
            switch (portal.pt)
            {
                case PortalType.StartPoint:
                case PortalType.Invisible:
                case PortalType.ScriptInvisible:
                case PortalType.Script:
                case PortalType.Collision:
                case PortalType.CollisionScript:
                case PortalType.CollisionCustomImpact:
                case PortalType.CollisionVerticalJump:
                    return null;
            }

            WzImage mapHelper = Program.FindImage("Map", "MapHelper.img");
            WzSubProperty gameParent = mapHelper?["portal"]?["game"] as WzSubProperty;
            WzSubProperty portalType = gameParent?[portal.pt.ToCode()] as WzSubProperty
                ?? gameParent?["pv"] as WzSubProperty;
            if (portalType == null || portalType["0"] is WzCanvasProperty)
                return portalType;

            WzSubProperty portalImage = portalType[portal.image ?? "default"] as WzSubProperty;
            return portalImage?["portalContinue"] as WzSubProperty ?? portalImage;
        }

        private static bool CanUseLivePreview(WzImageProperty source, BoardItem item)
        {
            if (source == null)
                return false;

            if (item is BackgroundInstance background)
            {
                Info.BackgroundInfo info = (Info.BackgroundInfo)background.BaseInfo;
                return background.type != BackgroundType.Regular ||
                    info.Type == Info.BackgroundInfoType.Animation ||
                    info.Type == Info.BackgroundInfoType.Spine;
            }

            if (source is WzRawDataProperty rawProperty && rawProperty.Name.EndsWith(".skel", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return source is WzSubProperty &&
                (source["1"] != null || source["spine"] != null || source.Parent?.Name == "spine");
        }

        private void ClearPreviewDrawables()
        {
            previewDrawables.Clear();
            nonLivePreviewItems.Clear();
            previewTexturePool.DisposeAll();
        }

        private static void ClearWzRenderTags(IEnumerable<WzObject> properties)
        {
            foreach (WzObject property in properties)
            {
                if (property == null)
                    continue;

                property.MSTag = null;
                property.MSTagSpine = null;
            }
        }

        public bool IsItemInRange(int x, int y, int w, int h, int xshift, int yshift)
        {
            // Get zoom from selected board, default to 1.0 if no board selected
            float zoom = selectedBoard?.Zoom ?? 1.0f;
            // When zoomed out (zoom < 1), more virtual space is visible, so divide viewport by zoom
            // When zoomed in (zoom > 1), less virtual space is visible
            float viewportWidth = _CurrentDXWindowSize.Width / zoom;
            float viewportHeight = _CurrentDXWindowSize.Height / zoom;
            return x + xshift + w > 0 && y + yshift + h > 0 && x + xshift < viewportWidth && y + yshift < viewportHeight;
        }
        #endregion

        #region Properties
        private volatile bool deviceReady;
        public bool DeviceReady
        {
            get { return deviceReady; }
            set
            {
                deviceReady = value;
                RequestRender();
            }
        }

        public FontEngine FontEngine
        {
            get { return fontEngine; }
        }

        public double MaxHScroll
        {
            get { return hScrollBar.Maximum; }
        }

        public double MaxVScroll
        {
            get { return vScrollBar.Maximum; }
        }

        /// <summary>
        /// Gets the graphic device for rendering on the multiboard
        /// </summary>
        public GraphicsDevice GraphicsDevice
        {
            get { return DxDevice; }
        }

        public List<Board> Boards
        {
            get
            {
                return boards;
            }
        }

        public Board SelectedBoard
        {
            get
            {
                return selectedBoard;
            }
            set
            {
                lock (this)
                {
                    if (selectedBoard != value)
                        selectedBoard?.PauseLivePreviewTime();

                    selectedBoard = value;
                    if (value != null)
                    {
                        AdjustScrollBars();
                    }
                }
                RequestRender();
            }
        }

        public Point MapSize
        {
            get
            {
                if (selectedBoard == null)
                    return new Point(0, 0);
                return selectedBoard.MapSize;
            }
        }

        public UserObjectsManager UserObjects
        {
            get
            {
                return userObjs;
            }
        }

        public bool AssertLayerSelected()
        {
            if (SelectedBoard.SelectedLayerIndex == -1)
            {
                MessageBox.Show(HaCreator.GUI.Localization.MapEditorText.Get("SelectRealLayer"), HaCreator.GUI.Localization.MapEditorText.Get("ErrorTitle"), System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
                return false;
            }
            return true;
        }
        #endregion

        #region Human I\O Handling
        private BoardItem GetHighestBoardItem(List<BoardItem> items)
        {
            if (items.Count < 1) return null;
            int highestZ = -1;
            BoardItem highestItem = null;
            int zSum;
            foreach (BoardItem item in items)
            {
                zSum = (item is LayeredItem) ? ((LayeredItem)item).Layer.LayerNumber * 100 + item.Z : 900 + item.Z;
                if (zSum > highestZ)
                {
                    highestZ = zSum;
                    highestItem = item;
                }
            }
            return highestItem;
        }

        public static int PhysicalToVirtual(int location, int center, int scroll, int origin)
        {
            return location - center + scroll + origin;
        }

        /// <summary>
        /// Converts physical (screen) coordinates to virtual (map) coordinates with zoom factor.
        /// Use this for mouse input handling when zoom is applied.
        /// </summary>
        public static int PhysicalToVirtual(int location, int center, int scroll, int origin, float zoom)
        {
            // First unscale the screen position by zoom, then convert to virtual
            return (int)(location / zoom) - center + scroll + origin;
        }

        public static int VirtualToPhysical(int location, int center, int scroll, int origin)
        {
            return location + center - scroll - origin;
        }

        /// <summary>
        /// Converts virtual (map) coordinates to physical (screen) coordinates with zoom factor.
        /// </summary>
        public static int VirtualToPhysical(int location, int center, int scroll, int origin, float zoom)
        {
            return (int)((location + center - scroll - origin) * zoom);
        }

        public static bool IsItemUnderRectangle(BoardItem item, Rectangle rect)
        {
            return (item.Right > rect.Left && item.Left < rect.Right && item.Bottom > rect.Top && item.Top < rect.Bottom);
        }

        public static bool IsItemInsideRectangle(BoardItem item, Rectangle rect)
        {
            return (item.Left > rect.Left && item.Right < rect.Right && item.Top > rect.Top && item.Bottom < rect.Bottom);
        }

        private void GetObjsUnderPointFromList(IMapleList list, Point locationVirtualPos, ref BoardItem itemUnderPoint, ref BoardItem selectedUnderPoint, ref bool selectedItemHigher)
        {
            if (!list.IsItem) 
                return;
            SelectionInfo sel = selectedBoard.GetUserSelectionInfo();
            if (list.ListType == ItemTypes.None)
            {
                for (int i = 0; i < list.Count; i++)
                {
                    BoardItem item = (BoardItem)list[i];
                    if (selectedBoard.Groups.IsBlocked(item)) continue;
                    if ((selectedBoard.EditedTypes & item.Type) != item.Type) continue;
                    if (IsPointInsideRectangle(locationVirtualPos, item.Left, item.Top, item.Right, item.Bottom) 
                        && !(item is HaCreator.MapEditor.Input.Mouse) 
                        && item.CheckIfLayerSelected(sel)
                        && !item.IsPixelTransparent(locationVirtualPos.X - item.Left, locationVirtualPos.Y - item.Top))
                    {
                        if (item.Selected)
                        {
                            selectedUnderPoint = item;
                            selectedItemHigher = true;
                        }
                        else
                        {
                            itemUnderPoint = item;
                            selectedItemHigher = false;
                        }
                    }
                }
            }
            else if ((selectedBoard.EditedTypes & list.ListType) == list.ListType)
            {
                for (int i = 0; i < list.Count; i++)
                {
                    BoardItem item = (BoardItem)list[i];
                    if (selectedBoard.Groups.IsBlocked(item)) continue;
                    if (IsPointInsideRectangle(locationVirtualPos, item.Left, item.Top, item.Right, item.Bottom) 
                        && !(item is HaCreator.MapEditor.Input.Mouse) 
                        && !(item is HaCreator.MapEditor.Input.Mouse) 
                        && item.CheckIfLayerSelected(sel) 
                        && !item.IsPixelTransparent(locationVirtualPos.X - item.Left, locationVirtualPos.Y - item.Top))
                    {
                        if (item.Selected)
                        {
                            selectedUnderPoint = item;
                            selectedItemHigher = true;
                        }
                        else
                        {
                            itemUnderPoint = item;
                            selectedItemHigher = false;
                        }
                    }
                }
            }
        }

        private BoardItemPair GetObjectsUnderPoint(Point location, out bool selectedItemHigher)
        {
            selectedItemHigher = false; //to stop VS from bitching
            BoardItem itemUnderPoint = null, selectedUnderPoint = null;
            float zoom = selectedBoard.Zoom;
            Point locationVirtualPos = new Point(PhysicalToVirtual(location.X, selectedBoard.CenterPoint.X, selectedBoard.hScroll, /*item.Origin.X*/0, zoom), PhysicalToVirtual(location.Y, selectedBoard.CenterPoint.Y, selectedBoard.vScroll, /*item.Origin.Y*/0, zoom));
            for (int i = 0; i < selectedBoard.BoardItems.AllItemLists.Length; i++)
            {
                GetObjsUnderPointFromList(selectedBoard.BoardItems.AllItemLists[i], locationVirtualPos, ref itemUnderPoint, ref selectedUnderPoint, ref selectedItemHigher);
            }
            return new BoardItemPair(itemUnderPoint, selectedUnderPoint);
        }

        private BoardItemPair GetObjectsUnderPoint(Point location)
        {
            bool foo;
            return GetObjectsUnderPoint(location, out foo);
        }

        private BoardItem GetObjectUnderPoint(Point location)
        {
            bool selectedItemHigher;
            BoardItemPair objsUnderPoint = GetObjectsUnderPoint(location, out selectedItemHigher);
            if (objsUnderPoint.SelectedItem == null && objsUnderPoint.NonSelectedItem == null) return null;
            else if (objsUnderPoint.SelectedItem == null) return objsUnderPoint.NonSelectedItem;
            else if (objsUnderPoint.NonSelectedItem == null) return objsUnderPoint.SelectedItem;
            else return selectedItemHigher ? objsUnderPoint.SelectedItem : objsUnderPoint.NonSelectedItem;
        }

        public static bool IsPointInsideRectangle(Point point, int left, int top, int right, int bottom)
        {
            if (bottom > point.Y && top < point.Y && left < point.X && right > point.X)
                return true;
            return false;
        }

        public void OnSaveRequested()
        {
            SaveRequested?.Invoke();
        }

        public void OnLoadRequested()
        {
            if (LoadRequested != null)
                LoadRequested.Invoke();
        }

        public void OnCloseTabRequested()
        {
            if (CloseTabRequested != null)
                CloseTabRequested.Invoke();
        }

        public void OnSwitchTabRequested(bool reverse)
        {
            if (SwitchTabRequested != null)
                SwitchTabRequested.Invoke(this, reverse);
        }

        public delegate void LeftMouseDownDelegate(Board selectedBoard, BoardItem item, BoardItem selectedItem, Point realPosition, Point virtualPosition, bool selectedItemHigher);
        public event LeftMouseDownDelegate LeftMouseDown;

        public delegate void LeftMouseUpDelegate(Board selectedBoard, BoardItem item, BoardItem selectedItem, Point realPosition, Point virtualPosition, bool selectedItemHigher);
        public event LeftMouseUpDelegate LeftMouseUp;

        public delegate void RightMouseClickDelegate(Board selectedBoard, BoardItem target, Point realPosition, Point virtualPosition, MouseState mouseState);
        public event RightMouseClickDelegate RightMouseClick;

        public delegate void MouseDoubleClickDelegate(Board selectedBoard, BoardItem target, Point realPosition, Point virtualPosition);
        public new event MouseDoubleClickDelegate MouseDoubleClick; //"new" is to make VS shut up with it's warnings

        public delegate void ShortcutKeyPressedDelegate(Board selectedBoard, bool ctrl, bool shift, bool alt, System.Windows.Forms.Keys key);
        public event ShortcutKeyPressedDelegate ShortcutKeyPressed;

        public delegate void MouseMovedDelegate(Board selectedBoard, Point oldPos, Point newPos, Point currPhysicalPos);
        public event MouseMovedDelegate MouseMoved;

        public delegate void ImageDroppedDelegate(Board selectedBoard, System.Drawing.Bitmap bmp, string name, Point pos);
        public event ImageDroppedDelegate ImageDropped;

        public event Action SaveRequested;
        public event Action LoadRequested;
        public event Action CloseTabRequested;
        public event EventHandler<bool> SwitchTabRequested;
        public event Action BackupCheck;
        internal event Action<bool> AutoBrushChanged;

        internal void NotifyAutoBrushChanged(Board board)
        {
            if (board != selectedBoard) return;
            bool active = board?.Mouse.AutoBrush != null;
            DxContainer.Cursor = active ? System.Windows.Forms.Cursors.Cross : System.Windows.Forms.Cursors.Default;
            AutoBrushChanged?.Invoke(active);
            RequestRender();
        }

        /// <summary>
        /// Mouse click
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void DxContainer_MouseClick(object sender, System.Windows.Forms.MouseEventArgs e)
        {
            if (selectedBoard?.Mouse.AutoBrush != null) return;
            // We only handle right click here because left click is handled more thoroughly by up-down handlers
            if (e.Button == System.Windows.Forms.MouseButtons.Right && RightMouseClick != null)
            {
                Point realPosition = new Point(e.X, e.Y);
                lock (this)
                {
                    float zoom = selectedBoard.Zoom;
                    RightMouseClick(
                        selectedBoard,
                        GetObjectUnderPoint(realPosition),
                        realPosition,
                        new Point(
                            PhysicalToVirtual(e.X, selectedBoard.CenterPoint.X, selectedBoard.hScroll, 0, zoom),
                            PhysicalToVirtual(e.Y, selectedBoard.CenterPoint.Y, selectedBoard.vScroll, 0, zoom)),
                        selectedBoard.Mouse.State);
                }
            }
        }

        /// <summary>
        /// Mouse double click
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void DxContainer_MouseDoubleClick(object sender, System.Windows.Forms.MouseEventArgs e)
        {
            if (selectedBoard?.Mouse.AutoBrush != null) return;
            if (e.Button == System.Windows.Forms.MouseButtons.Left && MouseDoubleClick != null)
            {
                Point realPosition = new Point(e.X, e.Y);
                lock (this)
                {
                    float zoom = selectedBoard.Zoom;
                    MouseDoubleClick(selectedBoard, GetObjectUnderPoint(realPosition), realPosition, new Point(PhysicalToVirtual(e.X, selectedBoard.CenterPoint.X, selectedBoard.hScroll, 0, zoom), PhysicalToVirtual(e.Y, selectedBoard.CenterPoint.Y, selectedBoard.vScroll, 0, zoom)));
                }
            }
        }

        /// <summary>
        /// Mouse wheel
        /// Wheelup = positive, Wheeldown = negative
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void DxContainer_MouseWheel(object sender, System.Windows.Forms.MouseEventArgs e)
        {
            int rotationDelta = e.Delta;
            //System.Diagnostics.Debug.Write("Rotation: " + rotationDelta);

            // wheel up = positive, wheel down = negative
            if (!AddHScrollbarValue((int)rotationDelta))
            {
                //AddVScrollbarValue((int)rotationDelta); // scroll v scroll bar instead if its not possible
            }
        }

        /// <summary>
        /// Mouse down
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void DxContainer_MouseDown(object sender, System.Windows.Forms.MouseEventArgs e)
        {
            if (selectedBoard == null)
                return;

            // If the mouse has not been moved while we were in focus (e.g. when clicking on the editor while another window focused), this event will be sent without a mousemove event preceding it.
            // We will move it to its correct position by invoking the move event handler manually.
            if (selectedBoard.Mouse.X != e.X || selectedBoard.Mouse.Y != e.Y)
            {
                // No need to lock because MouseMove locks anyway
                DxContainer_MouseMove(sender, e);
            }

            selectedBoard.Mouse.IsDown = true;
            if (selectedBoard.Mouse.AutoBrush is { } brush)
            {
                if (e.Button is System.Windows.Forms.MouseButtons.Left or System.Windows.Forms.MouseButtons.Right)
                {
                    lock (this) brush.Begin(new Point(selectedBoard.Mouse.X, selectedBoard.Mouse.Y), e.Button == System.Windows.Forms.MouseButtons.Right);
                    RequestRender();
                }
                return;
            }
            if (e.Button == System.Windows.Forms.MouseButtons.Left && LeftMouseDown != null)
            {
                bool selectedItemHigher;
                Point realPosition = new Point(e.X, e.Y);
                lock (this)
                {
                    float zoom = selectedBoard.Zoom;
                    BoardItemPair objsUnderMouse = GetObjectsUnderPoint(realPosition, out selectedItemHigher);
                    LeftMouseDown(selectedBoard, objsUnderMouse.NonSelectedItem, objsUnderMouse.SelectedItem, realPosition, new Point(PhysicalToVirtual(e.X, selectedBoard.CenterPoint.X, selectedBoard.hScroll, 0, zoom), PhysicalToVirtual(e.Y, selectedBoard.CenterPoint.Y, selectedBoard.vScroll, 0, zoom)), selectedItemHigher);
                }
            }
        }

        /// <summary>
        /// Mouse up
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void DxContainer_MouseUp(object sender, System.Windows.Forms.MouseEventArgs e)
        {
            if (selectedBoard == null)
                return;

            selectedBoard.Mouse.IsDown = false;
            if (selectedBoard.Mouse.AutoBrush is { } brush)
            {
                lock (this) brush.Finish();
                RequestRender();
                return;
            }
            if (e.Button == System.Windows.Forms.MouseButtons.Left && LeftMouseUp != null)
            {
                Point realPosition = new Point(e.X, e.Y);
                bool selectedItemHigher;
                lock (this)
                {
                    float zoom = selectedBoard.Zoom;
                    BoardItemPair objsUnderMouse = GetObjectsUnderPoint(realPosition, out selectedItemHigher);
                    LeftMouseUp(selectedBoard, objsUnderMouse.NonSelectedItem, objsUnderMouse.SelectedItem, realPosition, new Point(PhysicalToVirtual(e.X, selectedBoard.CenterPoint.X, selectedBoard.hScroll, 0, zoom), PhysicalToVirtual(e.Y, selectedBoard.CenterPoint.Y, selectedBoard.vScroll, 0, zoom)), selectedItemHigher);
                }
            }
        }

        /// <summary>
        /// Key down
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        public void DxContainer_KeyDown(object sender, System.Windows.Forms.KeyEventArgs e)
        {
            if (selectedBoard == null)
                return;

            lock (this)
            {
                if (e.Control || e.KeyCode == System.Windows.Forms.Keys.Escape)
                    selectedBoard.Mouse.AutoBrush?.Finish();
                if (ShortcutKeyPressed != null)
                {
                    bool ctrl = (System.Windows.Forms.Control.ModifierKeys & System.Windows.Forms.Keys.Control) == System.Windows.Forms.Keys.Control;
                    bool alt = (System.Windows.Forms.Control.ModifierKeys & System.Windows.Forms.Keys.Alt) == System.Windows.Forms.Keys.Alt;
                    bool shift = (System.Windows.Forms.Control.ModifierKeys & System.Windows.Forms.Keys.Shift) == System.Windows.Forms.Keys.Shift;
                    System.Windows.Forms.Keys filteredKeys = e.KeyData;

                    if (ctrl && (filteredKeys & System.Windows.Forms.Keys.Control) != 0)
                        filteredKeys = filteredKeys ^ System.Windows.Forms.Keys.Control;
                    if (alt && (filteredKeys & System.Windows.Forms.Keys.Alt) != 0)
                        filteredKeys = filteredKeys ^ System.Windows.Forms.Keys.Alt;
                    if (shift && (filteredKeys & System.Windows.Forms.Keys.Shift) != 0)
                        filteredKeys = filteredKeys ^ System.Windows.Forms.Keys.Shift;
                    lock (this)
                    {
                        ShortcutKeyPressed(selectedBoard, ctrl, shift, alt, filteredKeys);
                    }
                }
            }
        }

        /// <summary>
        /// Mouse move
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void DxContainer_MouseMove(object sender, System.Windows.Forms.MouseEventArgs e)
        {
            if (selectedBoard == null)
                return;

            lock (this)
            {
                Point realPosition = new Point(e.X, e.Y);
                float zoom = selectedBoard.Zoom;

                if (VirtualToPhysical(selectedBoard.Mouse.X, selectedBoard.CenterPoint.X, selectedBoard.hScroll, 0, zoom) != realPosition.X
                    || VirtualToPhysical(selectedBoard.Mouse.Y, selectedBoard.CenterPoint.Y, selectedBoard.vScroll, 0, zoom) != realPosition.Y)
                {
                    Point oldPos = new Point(selectedBoard.Mouse.X, selectedBoard.Mouse.Y);
                    Point newPos = new Point(PhysicalToVirtual(realPosition.X, selectedBoard.CenterPoint.X, selectedBoard.hScroll, 0, zoom), PhysicalToVirtual(realPosition.Y, selectedBoard.CenterPoint.Y, selectedBoard.vScroll, 0, zoom));
                    selectedBoard.Mouse.Move(newPos.X, newPos.Y);
                    selectedBoard.Mouse.AutoBrush?.Continue(newPos);

                    if (MouseMoved != null)
                        MouseMoved.Invoke(selectedBoard, oldPos, newPos, new Point(realPosition.X, realPosition.Y));
                }
            }
        }

        /// <summary>
        /// Drag enter
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void DxContainer_DragEnter(object sender, System.Windows.Forms.DragEventArgs e)
        {
            lock (this)
            {
                if (e.Data.GetDataPresent(DataFormats.FileDrop))
                    e.Effect = System.Windows.Forms.DragDropEffects.Copy;
                else
                    e.Effect = System.Windows.Forms.DragDropEffects.None;
            }
        }

        /// <summary>
        /// Drag drop
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void DxContainer_DragDrop(object sender, System.Windows.Forms.DragEventArgs e)
        {
            lock (this)
            {
                if (!e.Data.GetDataPresent(DataFormats.FileDrop))
                {
                    return;
                }
                if (selectedBoard == null || !AssertLayerSelected())
                    return;

                string[] data = (string[])e.Data.GetData(DataFormats.FileDrop);

                var client = DxContainer.PointToClient(new System.Drawing.Point(e.X, e.Y));
                var pivot = new Point(
                    PhysicalToVirtual(client.X, selectedBoard.CenterPoint.X, selectedBoard.hScroll, 0, selectedBoard.Zoom),
                    PhysicalToVirtual(client.Y, selectedBoard.CenterPoint.Y, selectedBoard.vScroll, 0, selectedBoard.Zoom));
                foreach (string file in data)
                {
                    if (file.EndsWith(".prefab.json", StringComparison.OrdinalIgnoreCase))
                    {
                        GUI.EditorPanels.PrefabBrowser.Place(selectedBoard, file, pivot);
                        continue;
                    }
                    System.Drawing.Bitmap bmp;
                    try
                    {
                        bmp = (System.Drawing.Bitmap)System.Drawing.Image.FromFile(file);
                    }
                    catch
                    {
                        continue;
                    }
                    if (ImageDropped != null)
                    {
                        ImageDropped.Invoke(selectedBoard, bmp, Path.GetFileNameWithoutExtension(file), pivot);
                    }
                }
            }
        }
        #endregion

        #region Event Handlers
        private System.Windows.Point _mousePoint; // Initial point of drag
        private bool _mousePointInitialized = false;
        public bool TriggerMouseWheel(System.Windows.Input.MouseEventArgs e, System.Windows.UIElement sender) // Were not overriding OnMouseWheel anymore because it's better to override it in mainform
        {
            lock (this)
            {
                if (!this.DeviceReady)
                    return false;

                System.Windows.Point newMousePoint = e.MouseDevice.GetPosition(sender);

                // Initialize mouse point on first call to prevent large delta from (0,0)
                if (!_mousePointInitialized)
                {
                    _mousePoint = newMousePoint;
                    _mousePointInitialized = true;
                    return true;
                }

                double oldvalue = vScrollBar.Value;
                var delta = _mousePoint - newMousePoint;
                double scrollValue = (delta.Length / 10) * vScrollBar.LargeChange;

                this._mousePoint = newMousePoint;

                if (vScrollBar.Value - scrollValue < vScrollBar.Minimum)
                    vScrollBar.Value = vScrollBar.Minimum;
                else if (vScrollBar.Value - scrollValue > vScrollBar.Maximum)
                    vScrollBar.Value = vScrollBar.Maximum;
                else
                    vScrollBar.Value -= (int)scrollValue;
                VScrollBar_Scroll(null, null);

                return true;
            }
        }


        public void AdjustScrollBars()
        {
            lock (this)
            {
                bool centerInitialView = selectedBoard != null
                    && selectedBoard.InitialViewPending
                    && _CurrentDXWindowSize.Width > 0
                    && _CurrentDXWindowSize.Height > 0
                    && (MapSize.X > 0 || MapSize.Y > 0);

                // Get zoom factor - when zoomed out, viewport covers more virtual space
                float zoom = selectedBoard?.Zoom ?? 1.0f;
                float viewportWidth = _CurrentDXWindowSize.Width / zoom;
                float viewportHeight = _CurrentDXWindowSize.Height / zoom;

                if (MapSize.X > viewportWidth)
                {
                    hScrollBar.IsEnabled = true;
                    hScrollBar.Maximum = MapSize.X - viewportWidth;
                    hScrollBar.Minimum = 0;
                    if (hScrollBar.Maximum < selectedBoard.hScroll)
                    {
                        hScrollBar.Value = hScrollBar.Maximum - 1;
                        selectedBoard.hScroll = (int)hScrollBar.Value;
                    }
                    else
                    {
                        hScrollBar.Value = selectedBoard.hScroll;
                    }
                }
                else
                {
                    hScrollBar.IsEnabled = false;
                    hScrollBar.Value = 0;
                    hScrollBar.Maximum = 0;
                }

                if (MapSize.Y > viewportHeight)
                {
                    vScrollBar.IsEnabled = true;
                    vScrollBar.Maximum = MapSize.Y - viewportHeight;
                    vScrollBar.Minimum = 0;
                    if (vScrollBar.Maximum < selectedBoard.vScroll)
                    {
                        vScrollBar.Value = vScrollBar.Maximum - 1;
                        selectedBoard.vScroll = (int)vScrollBar.Value;
                    }
                    else
                    {
                        vScrollBar.Value = selectedBoard.vScroll;
                    }
                }
                else
                {
                    vScrollBar.IsEnabled = false;
                    vScrollBar.Value = 0;
                    vScrollBar.Maximum = 0;
                }

                if (centerInitialView)
                {
                    selectedBoard.hScroll = (int)Math.Round(hScrollBar.Maximum / 2.0);
                    selectedBoard.vScroll = (int)vScrollBar.Maximum;
                    selectedBoard.MarkInitialViewInitialized();
                }
            }
        }


        private void ResetDevice()
        {
            // Note that this function has to be thread safe - it is called from the renderer thread
            /*if (form.WindowState == FormWindowState.Minimized) 
                return;*/
            pParams.BackBufferWidth = _CurrentDXWindowSize.Width;
            pParams.BackBufferHeight = _CurrentDXWindowSize.Height;
            DxDevice.Reset(pParams);
        }

        /// <summary>
        /// Adds the horizontal scroll bar value
        /// </summary>
        /// <param name="value"></param>
        /// <returns>True if scrolling is possible</returns>
        public bool AddHScrollbarValue(int value)
        {
            if (hScrollBar.Value + value == hScrollBar.Value)
                return false;

            SetHScrollbarValue((int) (hScrollBar.Value + value));

            // Update display
            HScrollBar_Scroll(null, null);
            return true;
        }

        /// <summary>
        /// Sets the horizontal scroll bar value
        /// </summary>
        /// <param name="value"></param>
        public void SetHScrollbarValue(int value)
        {
            lock (this)
            {
                hScrollBar.Value = value;
            }
        }

        /// <summary>
        /// Adds the horizontal scroll bar value
        /// </summary>
        /// <param name="value"></param>
        /// <returns>True if scrolling is possible</returns>
        public bool AddVScrollbarValue(int value)
        {
            if (vScrollBar.Value + value == hScrollBar.Value)
                return false;

            SetVScrollbarValue((int)(vScrollBar.Value + value));

            // Update display
            VScrollBar_Scroll(null, null);
            return true;
        }

        /// <summary>
        /// Sets the vertical scroll bar value
        /// </summary>
        /// <param name="value"></param>
        public void SetVScrollbarValue(int value)
        {
            lock (this)
            {
                vScrollBar.Value = value;
            }
        }

        /// <summary>
        /// Vertical scroll bar
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void VScrollBar_Scroll(object sender, System.Windows.Controls.Primitives.ScrollEventArgs e)
        {
            lock (this)
            {
                selectedBoard.vScroll = (int) vScrollBar.Value;
            }
        }

        /// <summary>
        /// Horizontal scroll bar
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void HScrollBar_Scroll(object sender, System.Windows.Controls.Primitives.ScrollEventArgs e)
        {
            lock (this)
            {
                selectedBoard.hScroll = (int) hScrollBar.Value;
            }
        }
        #endregion

        #region Events
        public delegate void UndoRedoDelegate();
        public event UndoRedoDelegate OnUndoListChanged;
        public event UndoRedoDelegate OnRedoListChanged;

        public delegate void LayerTSChangedDelegate(Layer layer);
        public event LayerTSChangedDelegate OnLayerTSChanged;

        public delegate void MenuItemClickedDelegate(BoardItem item);
        public event MenuItemClickedDelegate OnEditInstanceClicked;
        public event MenuItemClickedDelegate OnEditBaseClicked;
        public event MenuItemClickedDelegate OnSendToBackClicked;
        public event MenuItemClickedDelegate OnBringToFrontClicked;

        public delegate void ReturnToSelectionStateDelegate();
        public event ReturnToSelectionStateDelegate ReturnToSelectionState;

        public delegate void SelectedItemChangedDelegate(BoardItem selectedItem);
        public event SelectedItemChangedDelegate SelectedItemChanged;

        public event EventHandler BoardRemoved;
        public event EventHandler<bool> MinimapStateChanged;

        public void OnSelectedItemChanged(BoardItem selectedItem)
        {
            if (SelectedItemChanged != null) SelectedItemChanged.Invoke(selectedItem);
            RequestRender();
        }

        public void InvokeReturnToSelectionState()
        {
            if (ReturnToSelectionState != null) ReturnToSelectionState.Invoke();
        }

        public void SendToBackClicked(BoardItem item)
        {
            if (OnSendToBackClicked != null) OnSendToBackClicked.Invoke(item);
            RequestRender();
        }

        public void BringToFrontClicked(BoardItem item)
        {
            if (OnBringToFrontClicked != null) OnBringToFrontClicked.Invoke(item);
            RequestRender();
        }

        public void EditInstanceClicked(BoardItem item)
        {
            if (OnEditInstanceClicked != null) OnEditInstanceClicked.Invoke(item);
            RequestRender();
        }

        public void EditBaseClicked(BoardItem item)
        {
            if (OnEditBaseClicked != null) OnEditBaseClicked.Invoke(item);
            RequestRender();
        }

        public void LayerTSChanged(Layer layer)
        {
            if (OnLayerTSChanged != null) OnLayerTSChanged.Invoke(layer);
            RequestRender();
        }

        public void UndoListChanged()
        {
            if (OnUndoListChanged != null) OnUndoListChanged.Invoke();
            RequestRender();
        }

        public void RedoListChanged()
        {
            if (OnRedoListChanged != null) OnRedoListChanged.Invoke();
            RequestRender();
        }
        #endregion

        #region Static Settings
        public static float FirstSnapVerification;
        public static Color InactiveColor;
        public static Color RopeInactiveColor;
        public static Color FootholdInactiveColor;
        public static Color ChairInactiveColor;
        public static Color ToolTipInactiveColor;
        public static Color MiscInactiveColor;
        public static Color VRInactiveColor;
        public static Color MinimapBoundInactiveColor;

        static MultiBoard()
        {
            RecalculateSettings();
        }

        public static Color CreateTransparency(Color orgColor, int alpha)
        {
            return new Color(orgColor.R, orgColor.B, orgColor.G, alpha);
        }

        public static void RecalculateSettings()
        {
            int alpha = UserSettings.NonActiveAlpha;
            FirstSnapVerification = UserSettings.SnapDistance * 20;
            InactiveColor = CreateTransparency(Color.White, alpha);
            RopeInactiveColor = CreateTransparency(UserSettings.RopeColor, alpha);
            FootholdInactiveColor = CreateTransparency(UserSettings.FootholdColor, alpha);
            ChairInactiveColor = CreateTransparency(UserSettings.ChairColor, alpha);
            ToolTipInactiveColor = CreateTransparency(UserSettings.ToolTipColor, alpha);
            MiscInactiveColor = CreateTransparency(UserSettings.MiscColor, alpha);
            VRInactiveColor = CreateTransparency(UserSettings.VRColor, alpha);
            MinimapBoundInactiveColor = CreateTransparency(UserSettings.MinimapBoundColor, alpha);
        }
        #endregion
    }
}
