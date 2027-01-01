$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$root = Split-Path -Parent $PSScriptRoot
$bin = Join-Path $root 'src\OMNIX.Core\bin\Release'
# ui1007d27: relative/root-relative env WINDIR executed a
# planted csc.exe in the cwd; fully-qualified only.
if ($env:WINDIR -notmatch '^[A-Za-z]:[\\/]|^\\\\') { throw 'WINDIR is not fully qualified; refusing to run csc.exe from it.' }
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$wpf = Join-Path $framework 'WPF'
$source = @'
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Windows.Documents;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.AiGateway.Adapters;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Controls.Primitives;
using OMNIX.Core.Settings;
using OMNIX.Core.Context;
using OMNIX.Core.Tools;
using OMNIX.Core.Storage;
using System.Threading.Tasks;
using System.Reflection;
using System.IO;
using OMNIX.Core.Ui;
using OMNIX.Core.Localization;
using OMNIX.Core.Theming;
using OMNIX.Core.AiGateway;
class WorkspaceStartupRegression {
    static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    // PR209: gateway continuations capture the dispatcher (ConfigureAwait(true));
    // blocking the STA thread in GetResult() can deadlock permanently. Pump the
    // dispatcher with a deadline instead, so a stuck round fails named + fast.
    // The deadline must be enforced from OUTSIDE PushFrame: a frame-exit item
    // posted at Background priority is starved forever by continuous
    // Normal/Render/DataBind work (layout passes, timers, async continuations
    // from the lazy Settings/About pages), PushFrame then never returns, and
    // a deadline checked only outside PushFrame is unreachable -- that is how
    // the tail after VerificationEnforcementRegression hung to the 910s outer
    // kill. A timer thread therefore posts the frame exit at Send priority
    // (highest, cannot be starved) when the deadline expires; the normal exit
    // still drains the dispatcher to Background first, so no check is weakened.
    static void PushFrameBounded(int timeoutMs, Task completion) {
        var dispatcher=Dispatcher.CurrentDispatcher;
        var frame=new DispatcherFrame();
        Action exitFrame=()=>{ frame.Continue=false; };
        using(var deadline=new System.Threading.Timer(state=>{
            try { dispatcher.BeginInvoke(DispatcherPriority.Send,exitFrame); } catch {}
        },null,Math.Max(1,timeoutMs),System.Threading.Timeout.Infinite)) {
            if(completion!=null) {
                // Wake the pump as soon as the awaited work finishes instead
                // of waiting for a Background drain that may be starved.
                completion.ContinueWith(t=>{
                    try { dispatcher.BeginInvoke(DispatcherPriority.Send,exitFrame); } catch {}
                },System.Threading.Tasks.TaskContinuationOptions.ExecuteSynchronously);
            }
            dispatcher.BeginInvoke(DispatcherPriority.Background,exitFrame);
            Dispatcher.PushFrame(frame);
        }
    }
    static T WaitPumped<T>(Task<T> task, int timeoutMs, string what) {
        var deadline=Stopwatch.StartNew();
        while(!task.IsCompleted && deadline.ElapsedMilliseconds<timeoutMs) {
            PushFrameBounded((int)Math.Max(1,timeoutMs-deadline.ElapsedMilliseconds),task);
            // Dispatcher drained but the task is still running elsewhere:
            // yield briefly instead of hot-spinning PushFrame on a shared
            // runner; queued continuations run on the next pump.
            if(!task.IsCompleted) System.Threading.Thread.Sleep(5);
        }
        Check(task.IsCompleted, what+" timed out after "+timeoutMs+"ms (dispatcher pumped)");
        return task.GetAwaiter().GetResult();
    }
    static void PumpDispatcher(int timeoutMs, string what) {
        bool done=false;
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>done=true));
        PushFrameBounded(timeoutMs,null);
        Check(done, what+" dispatcher starved after "+timeoutMs+"ms");
    }
    // One short pump for deadline loops: PumpDispatcher throws when
    // Background work is starved for its whole slice, which made the
    // 5s deadline loops below fail on the first starved 1s slice instead
    // of retrying until their own deadline. PumpBriefly never throws on
    // starvation (the timer-enforced Send exit still bounds the slice);
    // the caller's deadline + completion check decide pass/fail.
    static void PumpBriefly() {
        PushFrameBounded(50,null);
        System.Threading.Thread.Sleep(5);
    }
    static void WaitPumpedTask(Task task, int timeoutMs, string what) {
        WaitPumped(task.ContinueWith(t=>{ t.GetAwaiter().GetResult(); return true; },
            System.Threading.Tasks.TaskContinuationOptions.ExecuteSynchronously),timeoutMs,what);
    }
    // Progress-aware pumped wait for long multi-round fixtures: a fixed
    // wall-clock deadline cannot tell a hung round from a slow shared
    // runner (PR226: segment no-progress arm reached call 16 at 83.8s,
    // ~5.2s/round, and false-failed the 100s cap while still advancing;
    // prior phases NativeContract 48.5s + PlanRecovery 31.2s prove the
    // runner, not the code, was slow). Fail only on a genuine stall --
    // no progress for stallMs -- or the absolute capMs bound; either
    // failure names progress + elapsed so the annotation is diagnosable.
    static T WaitPumpedProgress<T>(Task<T> task, Func<int> progress, int stallMs, int capMs, string what) {
        var clock=Stopwatch.StartNew(); int seen=progress(); long lastChange=0;
        while(!task.IsCompleted) {
            int now=progress();
            if(now!=seen) { seen=now; lastChange=clock.ElapsedMilliseconds; }
            if(clock.ElapsedMilliseconds-lastChange>=stallMs || clock.ElapsedMilliseconds>=capMs) break;
            PumpBriefly();
        }
        Check(task.IsCompleted, what+" stalled: progress="+seen+" elapsed="+clock.ElapsedMilliseconds+"ms stallLimit="+stallMs+"ms cap="+capMs+"ms (dispatcher pumped)");
        return WaitPumped(task,5000,what);
    }
    // Watchdog for synchronous steps no pumped wait can interrupt (WPF
    // construction, ElementHost CreateControl, layout, dropdown popups,
    // snapshots, dispose): a background timer names the step and exits
    // instead of hanging anonymously to the outer 910s kill. Every phase
    // is PhaseBounded with an explicit budget (inside the outer bound, so
    // a slow-but-healthy gateway phase is never false-failed).
    static readonly Stopwatch Clock=Stopwatch.StartNew();
    static volatile string WatchdogStep;
    static long WatchdogDeadlineMs;
    static int WatchdogBudgetMs;
    static System.Threading.Timer WatchdogTimer;
    static void ArmWatchdog(string name,int budgetMs) {
        WatchdogStep=name; WatchdogBudgetMs=budgetMs;
        System.Threading.Interlocked.Exchange(ref WatchdogDeadlineMs,
            Math.Min(Clock.ElapsedMilliseconds+budgetMs,900000));
        if(WatchdogTimer==null) {
            WatchdogTimer=new System.Threading.Timer(state=>{
                string step=WatchdogStep;
                if(step==null) return;
                if(Clock.ElapsedMilliseconds<System.Threading.Interlocked.Read(ref WatchdogDeadlineMs)) return;
                string line="PHASE "+step+" TIMEOUT budget "+WatchdogBudgetMs+"ms elapsed "+Clock.ElapsedMilliseconds+"ms (watchdog; synchronous step did not return)";
                Console.WriteLine(line); Console.Out.Flush();
                Console.Error.WriteLine(line); Console.Error.Flush();
                Environment.Exit(2);
            },null,1000,1000);
        }
    }
    // No unbounded Phase(): every phase carries an explicit budget sized
    // from its inner waits (gateway phases hold one/two 60s WaitPumped
    // rounds; sync phases must return in seconds even on a slow runner).
    // ArmWatchdog still caps every deadline at the 900s global bound, so
    // the sum of budgets may exceed the global cap -- a late phase gets
    // only the remaining global time and fails named, never anonymous.
    static void PhaseBounded(string name, int budgetMs, Action action) {
        Console.WriteLine("PHASE "+name+" start"); Console.Out.Flush();
        ArmWatchdog(name,budgetMs);
        var watch=Stopwatch.StartNew();
        try { action(); } finally { WatchdogStep=null; }
        Console.WriteLine("PHASE "+name+" done "+watch.ElapsedMilliseconds+"ms"); Console.Out.Flush();
    }
    static double Luminance(Color c) {
        Func<byte,double> f = b => { double v=b/255.0; return v<=0.04045 ? v/12.92 : Math.Pow((v+0.055)/1.055,2.4); };
        return 0.2126*f(c.R)+0.7152*f(c.G)+0.0722*f(c.B);
    }
    static void Contrast(Brush foreground, Brush background) {
        var f=foreground as SolidColorBrush; var b=background as SolidColorBrush;
        Check(f!=null && b!=null, "Theme brush missing");
        double a=Luminance(f.Color), z=Luminance(b.Color);
        Check((Math.Max(a,z)+0.05)/(Math.Min(a,z)+0.05)>=4.5, "Settings text contrast below 4.5:1: "+f.Color+" / "+b.Color);
    }
    static void Snapshot(FrameworkElement element, string name) {
        int width=(int)Math.Ceiling(element.ActualWidth), height=(int)Math.Ceiling(element.ActualHeight);
        Check(width>0 && height>0,"Screenshot layout missing");
        var bitmap=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32); bitmap.Render(element);
        var encoder=new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        Directory.CreateDirectory("build/artifact");
        using(var stream=File.Create("build/artifact/"+name+".png")) encoder.Save(stream);
    }
    static void SettingsRegression(WorkspaceView view) {
        foreach (ThemeMode mode in new[]{ThemeMode.Dark,ThemeMode.Light}) {
            // Each theme cycle reuses this WorkspaceView, and the live
            // activity block at the end of a cycle switches to the Chat
            // tab. Re-show Settings at the top of every cycle (not only
            // before the loop): otherwise the Light cycle opens its
            // provider/model/theme/language dropdowns on a collapsed
            // Settings page, where the popup never generates item
            // containers and the cycle fails as "Drop-down item missing".
            view.ShowSettingsTab();
            Check(((FrameworkElement)view.FindName("SettingsPage")).Visibility==Visibility.Visible,"Settings page not visible at start of "+mode+" cycle; dropdown assertions would run on a collapsed page");
            SettingsManager.Instance.Settings.Theme=mode; ThemeManager.Instance.ApplyTo(view);
            var settings=view.Settings;
            ((Expander)settings.FindName("GeneralSettingsExpander")).IsExpanded = true;
            var provider=(ComboBox)settings.FindName("ProviderCombo");
            provider.ItemsSource=new ProviderRegistry().All.Select(p=>p.Info).ToList();
            provider.DisplayMemberPath="DisplayName";
            // Registry is free-first (kilo first); this regression exercises the
            // Custom provider path, so select it by Id, never by position.
            provider.SelectedItem=((System.Collections.Generic.List<ProviderInfo>)provider.ItemsSource).First(p=>p.Id=="custom");
            Check(provider.SelectedItem.ToString()=="Custom Provider","Provider selected label must display its name");
            var model=(ComboBox)settings.FindName("ModelCombo");
            model.ItemsSource=new[]{"model-one", "model-two-with-a-long-name"};
            foreach (string name in new[]{"ProviderCombo","ModelCombo","ThemeCombo","LanguageCombo"}) {
                var combo=(ComboBox)settings.FindName(name); combo.ApplyTemplate();
                combo.IsDropDownOpen=true; combo.UpdateLayout();
                PumpDispatcher(30000,"settings dropdown");
                var border=(Border)combo.Template.FindName("DropDownBorder",combo);
                Contrast(combo.Foreground,combo.Background); Contrast(combo.Foreground,border.Background);
                var item=(ComboBoxItem)combo.ItemContainerGenerator.ContainerFromIndex(0);
                Check(item!=null,"Drop-down item missing"); item.ApplyTemplate(); item.UpdateLayout();
                Contrast(item.Foreground,item.Background);
                if(name=="ProviderCombo") Snapshot(border,"settings-dropdown-"+mode);
                combo.IsDropDownOpen=false;
            }
            model.Text="manually-entered-model"; model.ApplyTemplate();
            var editor=(TextBox)model.Template.FindName("PART_EditableTextBox",model);
            Check(editor!=null && editor.Visibility==Visibility.Visible,"Editable model input missing");
            editor.Text="edited-model-id";
            Check(model.Text=="edited-model-id","Editable model binding failed");
            Contrast(editor.Foreground,editor.Background);
            model.ItemsSource=new[]{"Custom Model"}; model.SelectedIndex=0;
            var manual=(TextBox)settings.FindName("ManualModelBox"); manual.Text="private/ExactModel";
            var effective=settings.GetType().GetProperty("EffectiveModelId",BindingFlags.NonPublic|BindingFlags.Instance);
            Check((string)effective.GetValue(settings,null)=="private/ExactModel","Manual model ID was lost");
            var busy=settings.GetType().GetMethod("SetProviderOperationBusy",BindingFlags.NonPublic|BindingFlags.Instance);
            busy.Invoke(settings,new object[]{true}); Check(!manual.IsEnabled,"Manual model can change during diagnostics");
            busy.Invoke(settings,new object[]{false}); Check(manual.IsEnabled,"Manual model stays disabled after diagnostics");
            var discovered=(List<string>)settings.GetType().GetField("_discoveredModels",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(settings);
            discovered.Clear(); discovered.AddRange(new[]{"CaseModel","casemodel"});
            settings.GetType().GetMethod("RefreshModelOptions",BindingFlags.NonPublic|BindingFlags.Instance).Invoke(settings,new object[]{"private/ExactModel"});
            // Clean Settings (Ali): discovered models live in the
            // model list below with keep checkboxes; the combo holds
            // only kept/saved models + the current exact ID, so a
            // catalog refresh must not flood it or change identity.
            Check(!model.Items.Contains("CaseModel") && !model.Items.Contains("casemodel") && model.Items.Contains("private/ExactModel") && model.Text=="private/ExactModel","Catalog refresh changed model identity or flooded combo with discovered models");

            var verified=(Dictionary<string,ModelVerificationResult>)settings.GetType().GetField("_modelVerification",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(settings);
            verified.Clear();
            verified["working-model"]=new ModelVerificationResult {ModelId="working-model",State=ModelVerificationState.Working,ToolCallingVerified=true};
            verified["text-model"]=new ModelVerificationResult {ModelId="text-model",State=ModelVerificationState.TextOnly};
            verified["denied-model"]=new ModelVerificationResult {ModelId="denied-model",State=ModelVerificationState.AccessDenied};
            settings.GetType().GetMethod("RenderModelList",BindingFlags.NonPublic|BindingFlags.Instance).Invoke(settings,null);
            var choices=(StackPanel)settings.FindName("VerifiedModelsPanel");
            Check(choices.Children.Count==3,"Verified model choices missing");
            foreach(Grid row in choices.Children) {
                Check(row.Children[0] is CheckBox,"Model row keep checkbox missing");
                var button=(Button)((StackPanel)row.Children[1]).Children[0];
                if(((TextBlock)button.Content).Text=="working-model") {
                    button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Check(model.Text=="working-model","Verified model click did not select model");
                    Check(SettingsManager.Instance.Settings.SavedModels["custom"].Contains("working-model"),"Verified choice not retained");
                    // Click persists WITHOUT Save (regression: combo was
                    // assigned after QueueSave snapshot of the old model).
                    Check(SettingsManager.Instance.Settings.Models["custom"]=="working-model","Model click did not persist selection");
                    Check(SettingsManager.Instance.Settings.EndpointConfig("custom").Model=="working-model","Model click did not persist custom endpoint model");
                    Check(SettingsManager.Instance.Settings.SelectedProviderId=="custom","Model click did not persist provider");
                }
                if(((TextBlock)button.Content).Text=="denied-model") Check(!button.IsEnabled,"Denied model is selectable");
            }
            Check(settings.FindName("VerifiedModelSearch")==null,"Settings search box must not exist");

            foreach(string changedField in new[]{"CustomBaseUrlBox","ApiKeyBox","CloudflareAccountBox","CustomApiTypeCombo"}) {
                discovered.Add("old-endpoint-model");
                verified["old-endpoint-model"]=new ModelVerificationResult {ModelId="old-endpoint-model",State=ModelVerificationState.Working};
                var begin=settings.GetType().GetMethod("BeginProviderOperation",BindingFlags.NonPublic|BindingFlags.Instance);
                var oldOperation=(CancellationTokenSource)begin.Invoke(settings,new object[]{25});
                try {
                    if(changedField=="ApiKeyBox") ((PasswordBox)settings.FindName(changedField)).Password="synthetic-test-key-"+mode;
                    else if(changedField=="CustomApiTypeCombo") {
                        var protocol=(ComboBox)settings.FindName(changedField); protocol.SelectedIndex=protocol.SelectedIndex==0?1:0;
                    }
                    else ((TextBox)settings.FindName(changedField)).Text="changed-"+mode;
                    Check(discovered.Count==0 && verified.Count==0,"Connection change retained stale model catalog/evidence: "+changedField);
                    Check(oldOperation.IsCancellationRequested,"Connection change retained active verification: "+changedField);
                    Check(settings.GetType().GetField("_providerOperation",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(settings)==null,"Stale operation can still publish model results");
                    Check(model.Text=="working-model","Connection change silently replaced the selected model");
                    Check(!model.Items.Contains("old-endpoint-model"),"Old endpoint catalog is still selectable");
                } finally { oldOperation.Dispose(); }
            }

            var testModelsButton=(Button)settings.FindName("TestModelsButton");
            Check(testModelsButton!=null && (string)testModelsButton.Content=="Test model(s)","Single Test model(s) control missing");
            Check(settings.FindName("TestButton")==null && settings.FindName("TestModelButton")==null &&
                  settings.FindName("VerifyModelsButton")==null && settings.FindName("ProviderDocsButton")==null,
                  "Removed Settings buttons must not exist");
            Check(settings.FindName("WorkingModelsOnlyCheck")==null && settings.FindName("ModelVerificationText")==null &&
                  settings.FindName("KeyStateText")==null && settings.FindName("ProviderLinkNote")==null,
                  "Removed Settings prose must not exist");
            var apiPlain=(TextBox)settings.FindName("ApiKeyPlainBox");
            var apiMasked=(PasswordBox)settings.FindName("ApiKeyBox");
            // ApiKeyEyeButton is a ToggleButton in XAML (checked =
            // plain text shown); casting it to Button throws
            // InvalidCastException on Windows (PR220 CI).
            var apiEye=(ToggleButton)settings.FindName("ApiKeyEyeButton");
            Check(apiPlain!=null && apiMasked!=null && apiEye!=null,"API key masked/eye controls missing");
            Check(apiPlain.Visibility==Visibility.Collapsed && apiMasked.Visibility==Visibility.Visible && apiMasked.PasswordChar=='*' && apiEye.IsChecked!=true,"API key must start masked with stars");
            // Eye on: plain box shows exactly the typed key; eye off:
            // masked stars return and the plain copy is cleared.
            string typedKey=apiMasked.Password;
            apiEye.IsChecked=true; apiEye.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(apiPlain.Visibility==Visibility.Visible && apiMasked.Visibility==Visibility.Collapsed && apiPlain.Text==typedKey,"API key eye did not reveal the typed key");
            apiEye.IsChecked=false; apiEye.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(apiPlain.Visibility==Visibility.Collapsed && apiPlain.Text.Length==0 && apiMasked.Visibility==Visibility.Visible && apiMasked.Password==typedKey,"API key eye did not re-mask the typed key");
            Check(settings.FindName("LoadModelsButton")!=null && settings.FindName("GetApiKeyButton")!=null,
                  "Detect models / Get API Key controls missing");
            // Elapsed seconds only in chat (Ali v0.3): no activity
            // box/status line in the pane; live follow-along is on
            // Excel itself, activity recorded in the monitor log.
            view.ShowChatTab();
            var liveChat=view.Chat;
            string liveLanguage=SettingsManager.Instance.Settings.UiLanguage;
            SettingsManager.Instance.Settings.UiLanguage="en";
            liveChat.SetBusy(true);
            liveChat.SetExecutionProvider("Kilo Gateway","model-x");
            liveChat.ShowOperation("waiting for model · Kilo Gateway · model-x · round 1","provider_request_sent");
            liveChat.ShowOperation("load_skill · excel-database","skill_load");
            liveChat.ShowOperation("3/12 · Headers · Sales!A1:F1 · tool=create_data_table · ribbon=Home · action=apply","stage_execution");
            // Heartbeat/phase-only report must not wipe internal history.
            liveChat.ShowOperation("","stage_execution");
            view.UpdateLayout();
            Check(((FrameworkElement)liveChat.FindName("ComposerStatusRow")).Visibility==Visibility.Visible,"Elapsed seconds row not visible while busy");
            Check(liveChat.FindName("ExecutionDetails")==null && liveChat.FindName("ExecutionText")==null && liveChat.FindName("ExecutionToggle")==null && liveChat.FindName("ExecutionHistory")==null,"Activity box/status line/toggle must not exist in chat");
            var liveElapsed=(TextBlock)liveChat.FindName("ExecutionElapsed");
            // Chat shows ONLY elapsed seconds (Ali); stage/tool labels
            // live in the internal monitor history, not the pane.
            Check(liveElapsed.Text.EndsWith("s") && !liveElapsed.Text.Contains("Waiting") && !liveElapsed.Text.Contains("Sales"),"Chat must show elapsed seconds only: "+liveElapsed.Text);
            Check(((System.Windows.Controls.Grid)liveChat.FindName("ComposerStatusRow")).Children.Count==1,"Elapsed row must contain only the seconds text");
            Check(liveElapsed.FontSize==12,"Elapsed seconds font size wrong");
            Check(((FrameworkElement)liveChat.FindName("ComposerFrame")).MaxHeight>=210,"Busy composer cap too small");
            liveChat.SetBusy(false);
            SettingsManager.Instance.Settings.UiLanguage=liveLanguage;
            Check(((FrameworkElement)liveChat.FindName("ComposerStatusRow")).Visibility==Visibility.Collapsed,"Elapsed seconds row survived request end");
            // All chats item lives in the resource ContextMenu: it must
            // resolve by name (no generated code-behind field exists).
            bool allChatsFound=false;
            foreach(var mi in liveChat.ActionsMenu.Items.OfType<MenuItem>()) if(mi.Name=="AllChatsMenuItem") allChatsFound=true;
            Check(allChatsFound,"All chats menu item missing from actions menu");
            // Restore the Settings page the elapsed-seconds block switched
            // away from: the snapshot below must show Settings, and the
            // next theme cycle must not inherit a collapsed page.
            view.ShowSettingsTab();
            view.UpdateLayout(); Snapshot(view,"settings-"+mode);
        }
    }
    static void CompactChatRegression(WorkspaceView view) {
        foreach(ThemeMode mode in new[]{ThemeMode.Dark,ThemeMode.Light}) {
            // Sub-step markers: this regression once timed out anonymously
            // inside the 90s phase budget (per-chunk direction detection
            // backtracked quadratically on the 51,200-char token below);
            // name the stage so any future stall is identified in the log.
            Console.WriteLine("PHASE CompactChatRegression "+mode+" start"); Console.Out.Flush();
            SettingsManager.Instance.Settings.Theme=mode;ThemeManager.Instance.ApplyTo(view);view.ShowChatTab();
            var chat=view.Chat;chat.ReloadMessages(new ChatTurn[0]);
            var first=chat.AppendTurn(new ChatTurn {Role=ChatRole.User,Text="First message",TimestampUtc=DateTime.UtcNow});
            var second=chat.AppendTurn(new ChatTurn {Role=ChatRole.Assistant,Text="Second message",TimestampUtc=DateTime.UtcNow});
            second.AppendStreamingText(" streamed");
            var conversation=(System.Windows.Controls.RichTextBox)chat.FindName("ConversationBox");
            var messagesScroll=(FrameworkElement)chat.FindName("MessagesScroll");
            Check(conversation.Visibility==Visibility.Collapsed && messagesScroll.Visibility==Visibility.Visible,"Message cards are not the default view");
            if (conversation.Visibility==Visibility.Collapsed)
                chat.GetType().GetMethod("OnTranscript",BindingFlags.NonPublic|BindingFlags.Instance).Invoke(chat,new object[]{null,null});
            Check(conversation.Visibility==Visibility.Visible && messagesScroll.Visibility==Visibility.Collapsed,"Continuous selection view did not open");
            string text=new System.Windows.Documents.TextRange(conversation.Document.ContentStart,conversation.Document.ContentEnd).Text;
            Check(text.Contains("First message") && text.Contains("Second message streamed"),"Continuous conversation dropped a turn or streaming update");
            conversation.SelectAll();
            Check(conversation.Selection.Text.Contains("First message") && conversation.Selection.Text.Contains("Second message streamed"),"Selection cannot span multiple messages");
            conversation.Selection.Select(conversation.Document.ContentEnd,conversation.Document.ContentEnd);
            var streamingSection=conversation.Document.Blocks.OfType<System.Windows.Documents.Section>().Last();
            var streamingParagraph=streamingSection.Blocks.FirstBlock;
            conversation.Selection.Select(streamingParagraph.ContentStart.GetPositionAtOffset(2),streamingParagraph.ContentStart.GetPositionAtOffset(7));
            string selectedPrefix=conversation.Selection.Text;
            Check(selectedPrefix.Length>0,"Streaming selection fixture has no text");
            string chunk=new string('x',512);
            for(int n=0;n<100;n++) second.AppendStreamingText(chunk);
            Console.WriteLine("PHASE CompactChatRegression "+mode+" streaming-done"); Console.Out.Flush();
            Check(Object.ReferenceEquals(streamingParagraph,streamingSection.Blocks.FirstBlock),"Streaming rebuilt the existing paragraph on every batch");
            Check(conversation.Selection.Text==selectedPrefix,"Streaming discarded a selection in previously rendered text");
            text=new System.Windows.Documents.TextRange(conversation.Document.ContentStart,conversation.Document.ContentEnd).Text;
            Check(text.Contains(new string('x',51200)),"Long incremental streaming lost or duplicated text");
            conversation.Selection.Select(conversation.Document.ContentEnd,conversation.Document.ContentEnd);
            second.ReplaceText("**Final answer**");
            text=new System.Windows.Documents.TextRange(conversation.Document.ContentStart,conversation.Document.ContentEnd).Text;
            Check(text.Contains("First message") && text.Contains("Final answer") && !text.Contains("Second message"),"Final response replacement duplicated or removed messages");
            var input=(TextBox)chat.FindName("InputBox");view.UpdateLayout();
            // Height is NaN (auto-sized between MinHeight/MaxHeight in XAML);
            // assert the rendered height and the compact bounds instead.
            Check(input.ActualHeight>0 && input.ActualHeight<=56 && input.MinHeight<=40 && input.MaxHeight<=120 && input.VerticalScrollBarVisibility==ScrollBarVisibility.Auto,"Composer is not compact and scrollable: actual="+input.ActualHeight+" min="+input.MinHeight+" max="+input.MaxHeight);
            Check(((RadioButton)view.FindName("TabSettings")).Visibility==Visibility.Visible,"Settings tab missing from top header");Check(view.FindName("BrandTitle")==null,"OMNIX brand label still inside pane");
            Check(chat.ActionsMenu.Items.Count>=6,"Header menu is missing conversation actions");
            chat.SetBusy(true);chat.SetBusy(false);
            Check(((FrameworkElement)chat.FindName("ComposerStatusRow")).Visibility==Visibility.Collapsed,"Finished composer status row still occupies chat space");
            view.UpdateLayout();Snapshot(view,"chat-compact-"+mode);
            // Toggle back to message cards: the next theme cycle reuses this
            // ChatView, and its first assertion is that cards are the default
            // view. Leaving the transcript open made the Light cycle fail
            // that assertion even though the Dark cycle had just opened it.
            chat.GetType().GetMethod("OnTranscript",BindingFlags.NonPublic|BindingFlags.Instance).Invoke(chat,new object[]{null,null});
            Check(conversation.Visibility==Visibility.Collapsed && messagesScroll.Visibility==Visibility.Visible,"Continuous selection view did not close back to message cards");
        }
    }
    class FakeHost : IHostAdapter, IIndexedHostAdapter, IOfficeAccessHost {
        public bool AllowWrites; public int Writes;
        public int AccessReads;
        public string ReadOfficeAccess() { AccessReads++; return "documentPresent=true; writeToolsExposed=true; readOnly=false; workbookStructureProtected=false"; }
        public int Reads;
        public HostType Host { get { return HostType.Excel; } }
        public string HostDisplayName { get { return "Excel"; } }
        public int ContextReads;
        public OfficeContext ReadContext() { ContextReads++; return new OfficeContext { Host=HostType.Excel,DocumentName="navigation-test.xlsx" }; }
        public string ReadSelection() { return "selection"; }
        public string ReadDocument(int max) { return "document"; }
        public string ReadDocumentMap(int offset) { Reads++; return "offset="+offset; }
        public string ReadDocumentSection(ToolArguments args) { Reads++; return "cell-data"; }
        public byte[] CaptureChartAsImage(string name) { return null; }
        public byte[] CaptureSlideAsImage(int index) { return null; }
        public byte[] CaptureCurrentViewAsImage() { return null; }
        public WritePreview PrepareWrite(string name,string json) { if (!AllowWrites) throw new NotSupportedException(); return new WritePreview { ToolName=name, ArgumentsJson=json, Title="Test", Before="empty", After="sample" }; }
        public void ApplyWrite(string name,string json) { if (!AllowWrites) throw new NotSupportedException(); Writes++; }
    }
    sealed class AccessProvider : IProviderAdapter {
        public int Calls; public bool CancelScenario;
        public ProviderInfo Info { get; private set; }
        public AccessProvider() { Info = new ProviderInfo { Id="custom", DisplayName="Test", Kind=ProviderKind.Cloud, Vision=VisionSupport.No }; }
        public void Configure(ProviderCredentials credentials) {}
        public bool SupportsVisionNow() { return false; }
        public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct) { return Task.FromResult<IReadOnlyList<string>>(new string[0]); }
        public Task<bool> TestConnectionAsync(CancellationToken ct) { return Task.FromResult(true); }
        public Task<ChatResponse> SendAsync(ChatRequest request,Action<string> delta,CancellationToken ct) {
            Calls++;
            string write="```omnix_tool\n{\"tool\":\"create_data_table\",\"args\":{\"sheet\":\"Test\",\"headers\":[\"ID\"],\"rows\":[[1]]}}\n```";
            string verify="```omnix_tool\n{\"tool\":\"read_document_section\",\"args\":{\"sheet\":\"Test\",\"row\":1,\"column\":1,\"rows\":2,\"columns\":1}}\n```";
            string answer = CancelScenario ? (Calls==1 ? write : "Write access is unavailable")
                : Calls==1 ? "Write access is unavailable" : Calls==2 ? write : Calls==3 ? verify : "Verified completed";
            if(delta!=null) delta(answer);
            return Task.FromResult(new ChatResponse { Text=answer });
        }
    }
    sealed class NativeWriteProvider : IProviderAdapter {
        public int Calls;
        public ProviderInfo Info { get; private set; }
        public NativeWriteProvider() { Info=new ProviderInfo{Id="custom",DisplayName="Native Fixture",Kind=ProviderKind.Cloud,Vision=VisionSupport.No}; }
        public void Configure(ProviderCredentials credentials) {}
        public bool SupportsVisionNow() { return false; }
        public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct) { return Task.FromResult<IReadOnlyList<string>>(new string[0]); }
        public Task<bool> TestConnectionAsync(CancellationToken ct) { return Task.FromResult(true); }
        public Task<ChatResponse> SendAsync(ChatRequest request,Action<string> delta,CancellationToken ct) {
            Calls++;
            if(Calls==1) return Task.FromResult(new ChatResponse {
                Text="",
                ToolCalls=new List<ProviderToolCall> {
                    new ProviderToolCall { Id="call-1", Name="omnix.create_data_table",
                        ArgumentsJson="{\"sheet\":\"NativeTest\",\"headers\":[\"ID\"],\"rows\":[[1]]}" }
                }
            });
            if(Calls==2) return Task.FromResult(new ChatResponse {
                Text="",
                ToolCalls=new List<ProviderToolCall> {
                    new ProviderToolCall { Id="call-2", Name="read_document_section",
                        ArgumentsJson="{\"sheet\":\"NativeTest\",\"row\":1,\"column\":1,\"rows\":2,\"columns\":1}" }
                }
            });
            return Task.FromResult(new ChatResponse { Text="Verified completed" });
        }
    }

    sealed class NoReadbackProvider : IProviderAdapter {
        public int Calls;
        public ProviderInfo Info { get; private set; }
        public NoReadbackProvider() { Info=new ProviderInfo{Id="custom",DisplayName="No Readback Fixture",Kind=ProviderKind.Cloud,Vision=VisionSupport.No}; }
        public void Configure(ProviderCredentials credentials) {}
        public bool SupportsVisionNow() { return false; }
        public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct) { return Task.FromResult<IReadOnlyList<string>>(new string[0]); }
        public Task<bool> TestConnectionAsync(CancellationToken ct) { return Task.FromResult(true); }
        public Task<ChatResponse> SendAsync(ChatRequest request,Action<string> delta,CancellationToken ct) {
            Calls++;
            if(Calls==1) return Task.FromResult(new ChatResponse {
                ToolCalls=new List<ProviderToolCall> {
                    new ProviderToolCall { Id="call-1", Name="write_to_cell", ArgumentsJson="{\"address\":\"A1\",\"value\":\"done\"}" }
                }
            });
            return Task.FromResult(new ChatResponse { Text="Everything is complete." });
        }
    }

    sealed class PlanProbe : OMNIX.Core.Agent.IPlanVerificationHost {
        public bool First = true;
        public bool Second = true;
        public string CheckPostcondition(Newtonsoft.Json.Linq.JObject check) {
            return ((string)check["address"] == "A1" ? First : Second) ? null : "Wrong native value";
        }
    }
    static void ExecutionPlanRegression() {
        var plan = new OMNIX.Core.Agent.ExecutionPlan();
        plan.Begin("write two cells", true);
        var first = new ToolCall { Name = ToolNames.WriteToCell, ArgumentsJson = "{\"sheet\":\"Sheet1\",\"address\":\"A1\",\"value\":1}" };
        Check(plan.BeforeWrite(first) != null, "Unplanned write accepted");
        string json = "{\"steps\":[{\"id\":\"one\",\"tool\":\"write_to_cell\",\"args\":{\"sheet\":\"Sheet1\",\"address\":\"A1\",\"value\":1},\"checks\":[{\"kind\":\"cell_value\",\"sheet\":\"Sheet1\",\"address\":\"A1\",\"value\":1}]},{\"id\":\"two\",\"tool\":\"write_to_cell\",\"args\":{\"sheet\":\"Sheet1\",\"address\":\"A2\",\"value\":2},\"checks\":[{\"kind\":\"cell_value\",\"sheet\":\"Sheet1\",\"address\":\"A2\",\"value\":2}]}]}";
        plan.Submit(json, HostType.Excel);
        var probe = new PlanProbe();
        Check(plan.BeforeWrite(new ToolCall { Name=ToolNames.WriteToCell, ArgumentsJson="{}" }) != null, "Mismatched plan arguments accepted");
        Check(plan.BeforeWrite(first) == null, "Exact planned write rejected");
        plan.AfterWrite(probe);
        Check(!plan.Complete, "Partial plan reported complete");
        bool rejected = false;
        try { plan.Submit(json.Replace("\"checks\":[", "\"checks\":[],\"ignored\":["), HostType.Excel); } catch(ArgumentException) { rejected=true; }
        Check(rejected, "Acceptance criteria were weakened after applying a write");
        var second = new ToolCall { Name=ToolNames.WriteToCell, ArgumentsJson="{\"sheet\":\"Sheet1\",\"address\":\"A2\",\"value\":2}" };
        Check(plan.BeforeWrite(second) == null, "Next planned write rejected");
        probe.First=false;
        plan.AfterWrite(probe);
        Check(!plan.Complete, "Later write invalidated an earlier step without detection");
        probe.First=true;
        plan.VerifyAll(probe);
        Check(plan.Complete, "Native postconditions did not complete plan");
        Check(plan.BeforeWrite(first)!=null, "Completed writes replayed");
        Check(!OMNIX.Core.Agent.OfficePostconditions.ValuesEqual("5",new Newtonsoft.Json.Linq.JValue(5)), "Numeric text accepted as a real number");
        Check(OMNIX.Core.Agent.OfficePostconditions.ValuesEqual(5.0,new Newtonsoft.Json.Linq.JValue(5)), "Equivalent numeric value rejected");
        foreach(string name in new[]{"gold","gold_shop","inventory","invoice"}) {
            var template=OMNIX.Core.Agent.OfficePlaybooks.Template(name,"Demo",HostType.Excel);
            var templatePlan=Newtonsoft.Json.Linq.JObject.Parse(template);
            foreach(Newtonsoft.Json.Linq.JObject step in (Newtonsoft.Json.Linq.JArray)templatePlan["steps"]) {
                ExcelTableBuilder.ValidatePlan(step["args"].ToString());
                foreach(Newtonsoft.Json.Linq.JObject check in (Newtonsoft.Json.Linq.JArray)step["checks"])
                    OMNIX.Core.Agent.ExecutionPlan.ValidateCheck(check,HostType.Excel);
            }
            if(name=="gold_shop") {
                Check(((Newtonsoft.Json.Linq.JArray)templatePlan["steps"]).Count==4,"Gold shop dropped a required sheet");
                Check(!template.Contains("@SALES@") && template.Contains("Demo — فروش"),"Gold shop sheet references unresolved");
                var quoted=OMNIX.Core.Agent.OfficePlaybooks.Template(name,"Ali's",HostType.Excel);
                Check(quoted.Contains("Ali''s — فروش"),"Cross-sheet formulas did not escape apostrophes");
                bool invalid=false; try {OMNIX.Core.Agent.OfficePlaybooks.Template(name,new string('x',31),HostType.Excel);} catch(ArgumentException){invalid=true;}
                Check(invalid,"Invalid generated sheet names were returned for later mutation");
            }
            var candidate=new OMNIX.Core.Agent.ExecutionPlan(); candidate.Begin("demo",true); candidate.Submit(template,HostType.Excel);
        }
        foreach(var host in new[]{HostType.Excel,HostType.Word,HostType.PowerPoint})
            Check(OMNIX.Core.Agent.OfficePlaybooks.Load(host,"gold shop").Contains("BUSINESS TASK GUIDE"), "Selective embedded playbook missing");
        Check(OMNIX.Core.Agent.OfficePostconditions.WordText("Title\r") == "Title", "Word paragraph marker retained");
        Check(OMNIX.Core.Agent.OfficePostconditions.WordText("A\r\a") == "A", "Word cell marker retained");
        Check(OMNIX.Core.Agent.OfficePostconditions.WordText(" A \r\a") == " A ", "Meaningful spaces lost");
        Check(OMNIX.Core.Agent.OfficePostconditions.WordText("A\rB\r\a") == "A\rB", "Meaningful paragraph break lost");
        Check(OMNIX.Core.Agent.OfficePostconditions.TextMatches("A\r\nB", "A\nB", true), "CRLF and LF equivalent content rejected");
        Check(OMNIX.Core.Agent.OfficePostconditions.TextMatches("A\rB", "A\nB", true), "Office CR and LF equivalent content rejected");
        Check(!OMNIX.Core.Agent.OfficePostconditions.TextMatches("A\n\nB", "A\nB", true), "Meaningful empty line lost");
        Check(!OMNIX.Core.Agent.OfficePostconditions.TextMatches("A \rB", "A\nB", true), "Meaningful trailing space lost");
        Check(!OMNIX.Core.Agent.OfficePostconditions.TextMatches("Title extra","Title",true), "Extra text passed exact acceptance");
        Check(OMNIX.Core.Agent.OfficePostconditions.TextMatches("Title extra","Title",false), "Legacy contains check changed");
        foreach(var host in new[]{HostType.Word,HostType.PowerPoint}) {
            var content = new Newtonsoft.Json.Linq.JObject();
            content["kind"]="table_content";
            content["table"]=1; content["slide"]=1; content["shape"]=1;
            content["cells"]=Newtonsoft.Json.Linq.JArray.Parse("[[\"ID\",\"Amount\"],[\"001\",\"20\"]]");
            OMNIX.Core.Agent.ExecutionPlan.ValidateCheck(content,host);
            foreach(string bad in new[]{"[]","[[\"ID\"],[]]","[[1]]","[[null]]"}) {
                var invalid=(Newtonsoft.Json.Linq.JObject)content.DeepClone();
                invalid["cells"]=Newtonsoft.Json.Linq.JArray.Parse(bad);
                bool rejectedCheck=false;try{OMNIX.Core.Agent.ExecutionPlan.ValidateCheck(invalid,host);}catch(ArgumentException){rejectedCheck=true;}
                Check(rejectedCheck,"Malformed table matrix accepted: "+bad);
            }
            var oversized=(Newtonsoft.Json.Linq.JObject)content.DeepClone();
            var rows=new Newtonsoft.Json.Linq.JArray();
            for(int row=0;row<9;row++) { var cells=new Newtonsoft.Json.Linq.JArray(); for(int col=0;col<8;col++) cells.Add("x"); rows.Add(cells); }
            oversized["cells"]=rows;
            bool tooLarge=false;try{OMNIX.Core.Agent.ExecutionPlan.ValidateCheck(oversized,host);}catch(ArgumentException){tooLarge=true;}
            Check(tooLarge,"Unbounded native table check accepted");
            var missing=(Newtonsoft.Json.Linq.JObject)content.DeepClone(); missing.Remove(host==HostType.Word?"table":"shape");
            bool unspecified=false;try{OMNIX.Core.Agent.ExecutionPlan.ValidateCheck(missing,host);}catch(ArgumentException){unspecified=true;}
            Check(unspecified,"Unspecified table target accepted");
            var exact=Newtonsoft.Json.Linq.JObject.Parse("{\"kind\":\"text\",\"paragraph\":1,\"slide\":1,\"shape\":1,\"text\":\"Title\",\"exact\":true}");
            OMNIX.Core.Agent.ExecutionPlan.ValidateCheck(exact,host);
            exact["exact"]="true"; bool invalidBool=false;
            try{OMNIX.Core.Agent.ExecutionPlan.ValidateCheck(exact,host);}catch(ArgumentException){invalidBool=true;}
            Check(invalidBool,"String exact flag accepted");
        }
        foreach(var host in new[]{HostType.Word,HostType.PowerPoint}) {
            string tool=host==HostType.Word?"rewrite_selected_text":"insert_slide";
            var step=new Newtonsoft.Json.Linq.JObject();step["id"]="content";step["tool"]=tool;
            step["args"]=Newtonsoft.Json.Linq.JObject.Parse("{\"text\":\"Title\",\"title\":\"Title\",\"index\":\"1\"}");
            var count=new Newtonsoft.Json.Linq.JObject(); count["kind"]=host==HostType.Word?"table_count":"slide_count";count["count"]=1;
            step["checks"]=new Newtonsoft.Json.Linq.JArray(count);
            var steps=new Newtonsoft.Json.Linq.JArray(step);
            Check(OMNIX.Core.Agent.RequestCoverage.Validate("create",steps,host)!=null,"Count-only content plan accepted");
            var exact=Newtonsoft.Json.Linq.JObject.Parse("{\"kind\":\"text\",\"paragraph\":1,\"slide\":1,\"shape\":1,\"text\":\"Title\",\"exact\":true}");
            step["checks"]=new Newtonsoft.Json.Linq.JArray(exact);
            Check(OMNIX.Core.Agent.RequestCoverage.Validate("create",steps,host)==null,"Exact content plan rejected");
            if(host==HostType.Word) {
                exact["text"]="Other";
                Check(OMNIX.Core.Agent.RequestCoverage.Validate("create",steps,host)!=null,"Wrong Word replacement acceptance passed");
            }
            if(host==HostType.PowerPoint) {
                exact["text"]="Other";
                Check(OMNIX.Core.Agent.RequestCoverage.Validate("create",steps,host)!=null,"Wrong slide title accepted");
                exact["text"]="Title";exact["slide"]=2;
                Check(OMNIX.Core.Agent.RequestCoverage.Validate("create",steps,host)!=null,"Different slide accepted as creation evidence");
                exact["slide"]=1;step["args"]["body"]="Body";
                Check(OMNIX.Core.Agent.RequestCoverage.Validate("create",steps,host)!=null,"Missing slide body acceptance passed");
                var body=(Newtonsoft.Json.Linq.JObject)exact.DeepClone();body["text"]="Body";body["shape"]=2;
                ((Newtonsoft.Json.Linq.JArray)step["checks"]).Add(body);
                Check(OMNIX.Core.Agent.RequestCoverage.Validate("create",steps,host)==null,"Complete slide content criteria rejected");
                step["args"]["body"]="Line1\nLine2";body["text"]="Line1\rLine2";
                Check(OMNIX.Core.Agent.RequestCoverage.Validate("create",steps,host)==null,"Equivalent Office line endings failed plan coverage");
                step["args"]["index"]="0";
                Check(OMNIX.Core.Agent.RequestCoverage.Validate("create",steps,host)!=null,"Unresolved append target accepted");
            }
        }
        foreach(var host in new[]{HostType.Word,HostType.PowerPoint}) {
            string[] names=host==HostType.Word?new[]{"report","letter","meeting"}:new[]{"briefing","training","sales"};
            foreach(string name in names) {
                // Per-host options: Template rejects unknown options
                // (Word has no startIndex, PowerPoint has no rtl).
                var options=new Newtonsoft.Json.Linq.JObject();options["name"]=name;options["title"]="Exact title";if(host==HostType.PowerPoint)options["startIndex"]=4;else options["rtl"]=true;
                var result=Newtonsoft.Json.Linq.JObject.Parse(OMNIX.Core.Agent.OfficePlaybooks.Template(options,host));
                var steps=(Newtonsoft.Json.Linq.JArray)result["steps"];
                // Canned templates are DocumentCompiler output, not the old
                // hand-authored plans: Word is title + two heading/body
                // pairs (5 paragraph.write steps); PowerPoint is one
                // insert_slide per slide (3 steps). Slide formatting and
                // script-aware alignment live inside insert_slide itself
                // (ApplyTextDesign), so separate alignment steps would
                // fight it. Pin tool, order, targets and native
                // postconditions below, not only the step count.
                Check(steps.Count==(host==HostType.Word?5:3),"Host template lost ordered creation/formatting steps: "+host+"/"+name+" has "+steps.Count);
                Check(OMNIX.Core.Agent.RequestCoverage.Validate("create",steps,host)==null,"Host template acceptance is incomplete");
                if(host==HostType.Word) {
                    string[] roles=new[]{"title","heading","body","heading","body"};
                    for(int i=0;i<steps.Count;i++) {
                        var step=(Newtonsoft.Json.Linq.JObject)steps[i];
                        var args=(Newtonsoft.Json.Linq.JObject)step["args"]["args"];
                        Check((string)step["id"]=="paragraph-"+(i+1),"Word template step order/id changed at "+i);
                        Check((string)step["tool"]=="execute_office_capability" && (string)step["args"]["capability"]=="paragraph.write","Word template step tool changed at "+i);
                        Check((int)args["paragraph"]==i+1 && (string)args["role"]==roles[i],"Word template paragraph/role order changed at "+i);
                        Check(!string.IsNullOrWhiteSpace((string)args["text"]),"Word template paragraph text empty at "+i);
                        Check((bool)args["requireBlankDocument"]==(i==0),"Word template blank-document guard misplaced at "+i);
                        WordParagraphWriter.Validate(args);
                        var checks=(Newtonsoft.Json.Linq.JArray)step["checks"];
                        Check(checks.Count==3 && (string)checks[0]["kind"]=="text" && (string)checks[1]["kind"]=="paragraph_style" && (string)checks[2]["kind"]=="paragraph_format","Word template lacks ordered native text/role/format checks at "+i);
                        Check((int)checks[0]["paragraph"]==i+1 && (int)checks[1]["paragraph"]==i+1 && (int)checks[2]["paragraph"]==i+1 && (bool)checks[0]["exact"] && (string)checks[0]["text"]==(string)args["text"],"Word template checks target wrong paragraph/text at "+i);
                    }
                    Check((string)steps[0]["args"]["args"]["text"]=="Exact title","Word template lost requested title");
                    var weakened=(Newtonsoft.Json.Linq.JArray)steps.DeepClone();
                    ((Newtonsoft.Json.Linq.JArray)weakened[0]["checks"]).RemoveAt(2);
                    Check(OMNIX.Core.Agent.RequestCoverage.Validate("create",weakened,host)!=null,"Weak Word formatting criteria passed");
                } else {
                    for(int i=0;i<steps.Count;i++) {
                        var step=(Newtonsoft.Json.Linq.JObject)steps[i];
                        int slide=4+i;
                        Check((string)step["id"]=="slide-"+slide,"Slide template step order/id changed at "+i);
                        Check((string)step["tool"]=="insert_slide","Slide template must create and format each slide in one insert_slide step at "+i);
                        Check((string)step["args"]["index"]==slide.ToString(),"Slide template lost exact insertion target at "+i);
                        Check(!string.IsNullOrWhiteSpace((string)step["args"]["title"]) && !string.IsNullOrWhiteSpace((string)step["args"]["body"]),"Slide template title/body empty at "+i);
                        var checks=(Newtonsoft.Json.Linq.JArray)step["checks"];
                        Check(checks.Count==4 && (string)checks[0]["kind"]=="text" && (string)checks[0]["placeholder"]=="title" && (string)checks[1]["kind"]=="shape_bounds" && (string)checks[1]["placeholder"]=="title" && (string)checks[2]["kind"]=="text" && (string)checks[2]["placeholder"]=="body" && (string)checks[3]["kind"]=="shape_bounds" && (string)checks[3]["placeholder"]=="body","Slide template lacks ordered title/body text+bounds checks at "+i);
                        foreach(Newtonsoft.Json.Linq.JObject check in checks)
                            Check((int)check["slide"]==slide && check["shape"]==null,"Slide template check targets wrong slide or a shape index at "+i);
                        Check((bool)checks[0]["exact"] && (string)checks[0]["text"]==(string)step["args"]["title"] && (bool)checks[2]["exact"] && (string)checks[2]["text"]==(string)step["args"]["body"],"Slide template exact checks do not match slide content at "+i);
                    }
                    Check((string)steps[0]["args"]["title"]=="Exact title","Slide template lost requested title");
                    var weakened=(Newtonsoft.Json.Linq.JArray)steps.DeepClone();
                    ((Newtonsoft.Json.Linq.JArray)weakened[0]["checks"]).RemoveAt(2);
                    Check(OMNIX.Core.Agent.RequestCoverage.Validate("create",weakened,host)!=null,"Weak slide body criteria passed");
                    options.Remove("startIndex");bool rejectedIndex=false;
                    try{OMNIX.Core.Agent.OfficePlaybooks.Template(options,host);}catch(ArgumentException){rejectedIndex=true;}
                    Check(rejectedIndex,"Uninspected PowerPoint append target accepted");
                }
                options["title"]="Bad\nTitle";bool badTitle=false;
                try{OMNIX.Core.Agent.OfficePlaybooks.Template(options,host);}catch(ArgumentException){badTitle=true;}
                Check(badTitle,"Control characters in template title accepted");
            }
        }
        var paragraphArgs=Newtonsoft.Json.Linq.JObject.Parse("{\"paragraph\":1,\"text\":\"Title\",\"expectedBefore\":\"\",\"role\":\"title\"}");
        WordParagraphWriter.Validate(paragraphArgs);
        foreach(string field in new[]{"paragraph","text","expectedBefore","role"}) {
            var invalid=(Newtonsoft.Json.Linq.JObject)paragraphArgs.DeepClone();invalid.Remove(field);
            bool rejectedParagraph=false;try{WordParagraphWriter.Validate(invalid);}catch(ArgumentException){rejectedParagraph=true;}
            Check(rejectedParagraph,"Missing paragraph field accepted: "+field);
        }
        paragraphArgs["text"]="Two\nParagraphs";bool multiple=false;
        try{WordParagraphWriter.Validate(paragraphArgs);}catch(ArgumentException){multiple=true;}
        Check(multiple,"Multi-paragraph text accepted by a one-paragraph operation");
        plan.SaveCheckpoint = text => { throw new IOException("disk unavailable"); };
        plan.VerifyAll(probe);
        Check(plan.Complete, "Checkpoint failure changed native verification result");
    }

    sealed class ScopeIdentityHost : FakeHost, IRequestScopeIdentityHost {
        public int IdentityReads; public string IdentityName="navigation-test.xlsx";
        public OfficeContext ReadScopeIdentity() {IdentityReads++; return new OfficeContext {Host=HostType.Excel,DocumentName=IdentityName};}
    }
    static void ScopeIdentityRegression() {
        var host=new ScopeIdentityHost();
        using(var controller=new WorkspaceController(host,new ChatHistoryStore())) {
            controller.RefreshContextBar();
            string key=(string)typeof(WorkspaceController).GetField("_docKey",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(controller);
            int version=(int)typeof(WorkspaceController).GetField("_documentScopeVersion",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(controller);
            var validate=typeof(WorkspaceController).GetMethod("ValidateCurrentOfficeDocumentScope",BindingFlags.NonPublic|BindingFlags.Instance);
            int heavyReads=host.ContextReads;
            Check((bool)validate.Invoke(controller,new object[]{key,version}),"Identity-only scope rejected current document");
            Check(host.ContextReads==heavyReads && host.IdentityReads==1,"Scope validation performed a full content scan");
            host.IdentityName="another.xlsx";
            Check(!(bool)validate.Invoke(controller,new object[]{key,version}),"Identity-only validation accepted a changed document");
        }
    }
    sealed class AcceptanceProbe : OMNIX.Core.Agent.IPlanVerificationHost {
        public bool Accept; public int Reads;
        public string CheckPostcondition(Newtonsoft.Json.Linq.JObject check) { Reads++; return Accept ? null : "mismatch"; }
    }
    static Newtonsoft.Json.Linq.JObject PlanStep(string id) {
        return Newtonsoft.Json.Linq.JObject.Parse("{\"id\":\""+id+"\",\"tool\":\"write_to_cell\",\"args\":{\"sheet\":\"Sheet1\",\"address\":\"A1\",\"value\":1},\"checks\":[{\"kind\":\"cell_value\",\"sheet\":\"Sheet1\",\"address\":\"A1\",\"value\":1}]}");
    }
    static Newtonsoft.Json.Linq.JObject PlanEnvelope(Newtonsoft.Json.Linq.JArray steps, bool append=false) {
        var result=new Newtonsoft.Json.Linq.JObject(); result["steps"]=steps; if(append)result["append"]=true; return result;
    }
    static void TaskLifecycleRegression() {
        var steps=new Newtonsoft.Json.Linq.JArray(PlanStep("one"));
        Check(OMNIX.Core.Agent.RequestCoverage.Validate("اسم دکان در بالا باشد",steps,HostType.Excel)!=null,"Missing separate heading accepted");
        Check(OMNIX.Core.Agent.RequestCoverage.Validate("Add formula",steps,HostType.Excel)!=null,"Missing explicit formula accepted");
        Check(OMNIX.Core.Agent.RequestCoverage.Validate("شیت «فروش» بساز",steps,HostType.Excel)!=null,"Missing named sheet accepted");
        Check(OMNIX.Core.Agent.RequestCoverage.Validate("create table with no formula",steps,HostType.Excel)==null,"No-formula request falsely required formula");
        var heading=PlanStep("heading"); ((Newtonsoft.Json.Linq.JArray)heading["checks"]).Add(Newtonsoft.Json.Linq.JObject.Parse("{\"kind\":\"heading\",\"sheet\":\"Sheet1\",\"address\":\"A1:H2\",\"text\":\"Shop\",\"aboveTable\":\"A4:H5\"}"));
        ((Newtonsoft.Json.Linq.JArray)heading["checks"]).Add(Newtonsoft.Json.Linq.JObject.Parse("{\"kind\":\"table\",\"sheet\":\"Sheet1\",\"address\":\"A4:H5\"}"));
        Check(OMNIX.Core.Agent.RequestCoverage.Validate("shop name above table",new Newtonsoft.Json.Linq.JArray(heading),HostType.Excel)==null,"Valid heading coverage rejected");
        Check(OMNIX.Core.Agent.RequestCoverage.Validate("shop name \"Different\" above table",new Newtonsoft.Json.Linq.JArray(heading),HostType.Excel)!=null,"Wrong explicit heading text accepted");
        var described=OMNIX.Core.Agent.RequestCoverage.Describe("shop name \"Shop\" above table, sheet \"Sales\"",HostType.Excel);
        Check(described.Contains("explicitHeadingText") && described.Contains("Sales"),"Original explicit requirements not exposed to the model");
        var wrongTable=(Newtonsoft.Json.Linq.JObject)heading.DeepClone(); wrongTable["checks"][2]["sheet"]="Other";
        Check(OMNIX.Core.Agent.RequestCoverage.Validate("shop name above table",new Newtonsoft.Json.Linq.JArray(wrongTable),HostType.Excel)!=null,"Heading matched a table on a different sheet");
        foreach(string invalidTable in new[]{"{\"kind\":\"table\",\"sheet\":\"S\",\"address\":\"A1:B2\",\"rows\":-1}","{\"kind\":\"table\",\"sheet\":\"S\",\"address\":\"A1:B2\",\"headers\":[\"ID\",\"ID\"]}","{\"kind\":\"table\",\"sheet\":\"S\",\"address\":\"A1:B3\",\"rows\":2,\"keyColumn\":1,\"keys\":[\"X\",\"X\"]}"}) {
            bool rejectedTable=false; try {OMNIX.Core.Agent.ExecutionPlan.ValidateCheck(Newtonsoft.Json.Linq.JObject.Parse(invalidTable),HostType.Excel);} catch(ArgumentException){rejectedTable=true;}
            Check(rejectedTable,"Malformed native table criterion accepted");
        }
        var teachingView=new OMNIX.Core.Ui.ChatView();
        var preferences=SettingsManager.Instance.Settings;bool priorTeaching=preferences.ExecutionTeachingMode;
        try {
            teachingView.SetBusy(true);preferences.ExecutionTeachingMode=false;teachingView.ShowOperation("write_to_cell","inspect");
            Check(teachingView.FindName("ExecutionLesson")==null && teachingView.FindName("ExecutionText")==null,"Teaching/activity text must not exist in chat");
            preferences.ExecutionTeachingMode=true;
            foreach(string phase in new[]{"inspect","preview","confirmation_wait","apply","stage_execution","repair","verify","stage_verify","visual","incomplete","verified","complete","waiting","provider_request_sent","first_token","streaming","retry","failover","preparing","processing","context_read","skill_load","provider_resolved","tool_call_received","plan_compile","skill_loaded_waiting_build","deterministic_rescue","timeout","failed","cancelled"}) {
                teachingView.ShowOperation("write_to_cell",phase);
                Check(((TextBlock)teachingView.FindName("ExecutionElapsed")).Text.Length>0 && !((TextBlock)teachingView.FindName("ExecutionElapsed")).Text.Contains("write_to_cell"),"Chat must show elapsed seconds only for stage "+phase);
            }
            teachingView.SetBusy(false);Check(((FrameworkElement)teachingView.FindName("ComposerStatusRow")).Visibility==Visibility.Collapsed,"Stale elapsed row remained after completion");
            var roundtrip=Newtonsoft.Json.JsonConvert.DeserializeObject<OMNIX.Core.Settings.OmnixSettings>(Newtonsoft.Json.JsonConvert.SerializeObject(preferences));
            Check(roundtrip.ExecutionTeachingMode,"Teaching preference did not persist");
            Check(!Newtonsoft.Json.JsonConvert.DeserializeObject<OMNIX.Core.Settings.OmnixSettings>("{}").ExecutionTeachingMode,"Old settings silently enabled teaching mode");
        } finally {preferences.ExecutionTeachingMode=priorTeaching;}
        var plan=new OMNIX.Core.Agent.ExecutionPlan(); plan.Begin("write cells",true);
        plan.Submit(PlanEnvelope(steps).ToString(),HostType.Excel);
        var probe=new AcceptanceProbe {Accept=true};
        var call=new ToolCall {Name=ToolNames.WriteToCell,ArgumentsJson=steps[0]["args"].ToString()};
        Check(plan.BeforeWrite(call)==null,"Initial step rejected"); plan.MarkApplying(); plan.AfterWrite(probe);
        Check(plan.Complete,"Native accepted step incomplete");
        plan.Submit(PlanEnvelope(new Newtonsoft.Json.Linq.JArray(PlanStep("two")),true).ToString(),HostType.Excel);
        Check(!plan.Complete && plan.VerifiedStepCount==1,"Appending lost acceptance or reported completion too early");
        bool duplicate=false; try {plan.Submit(PlanEnvelope(new Newtonsoft.Json.Linq.JArray(PlanStep("two")),true).ToString(),HostType.Excel);} catch(ArgumentException){duplicate=true;}
        Check(duplicate,"Duplicate appended step ID accepted");
        string saved=plan.Snapshot(); var resumed=new OMNIX.Core.Agent.ExecutionPlan {PreviousCheckpoint=saved}; resumed.Begin("continue",true);
        Check(resumed.TryResume("continue",HostType.Excel,probe) && resumed.VerifiedStepCount==1 && !resumed.Complete,"Partial task not safely resumed");
        Check(resumed.OriginalRequest=="write cells","Resume lost original goal");
        var wrong=new OMNIX.Core.Agent.ExecutionPlan {PreviousCheckpoint=saved}; wrong.Begin("continue",true);
        Check(!wrong.TryResume("continue",HostType.Word,probe),"Cross-host checkpoint accepted");
        var unrelated=new OMNIX.Core.Agent.ExecutionPlan {PreviousCheckpoint=saved}; unrelated.Begin("new task",true);
        Check(!unrelated.TryResume("new task",HostType.Excel,probe),"Unrelated request resumed old task");
        var creation=PlanStep("create"); creation["tool"]="create_data_table";
        creation["args"]=Newtonsoft.Json.Linq.JObject.Parse("{\"sheet\":\"Sheet1\",\"headers\":[\"ID\"],\"rows\":[[1]]}");
        var secondCreation=(Newtonsoft.Json.Linq.JObject)creation.DeepClone();secondCreation["id"]="second";secondCreation["args"]["sheet"]="Later";
        var guarded=new OMNIX.Core.Agent.ExecutionPlan();guarded.Begin("create two sheets",true);int inspections=0;
        bool collision=false;try{guarded.Submit(PlanEnvelope(new Newtonsoft.Json.Linq.JArray(creation,secondCreation)).ToString(),HostType.Excel,name=>{inspections++;return name=="Later";});}catch(ArgumentException){collision=true;}
        Check(collision && inspections==2 && guarded.BeforeWrite(new ToolCall {Name=ToolNames.CreateDataTable,ArgumentsJson=creation["args"].ToString()}).Contains("PLAN REQUIRED"),"Later destination collision accepted a writable partial plan");
        secondCreation["args"]["sheet"]="sheet1";
        bool repeated=false;try{guarded.Submit(PlanEnvelope(new Newtonsoft.Json.Linq.JArray(creation,secondCreation)).ToString(),HostType.Excel);}catch(ArgumentException){repeated=true;}
        Check(repeated,"Case-insensitive duplicate creation destinations accepted");
        var uncertain=new OMNIX.Core.Agent.ExecutionPlan(); uncertain.Begin("create",true);
        uncertain.Submit(PlanEnvelope(new Newtonsoft.Json.Linq.JArray(creation)).ToString(),HostType.Excel);
        var createCall=new ToolCall {Name=ToolNames.CreateDataTable,ArgumentsJson=creation["args"].ToString()};
        Check(uncertain.BeforeWrite(createCall)==null,"Initial creation rejected"); uncertain.MarkApplying();
        var recovered=new OMNIX.Core.Agent.ExecutionPlan {PreviousCheckpoint=uncertain.Snapshot()}; recovered.Begin("ادامه",true); probe.Accept=false;
        Check(recovered.TryResume("ادامه",HostType.Excel,probe),"Uncertain checkpoint not inspected");
        Check(recovered.BeforeWrite(createCall)!=null,"Uncertain additive creation replayed");
        int reads=probe.Reads; var corrupt=new OMNIX.Core.Agent.ExecutionPlan {PreviousCheckpoint="not json"}; corrupt.Begin("continue",true);
        Check(!corrupt.TryResume("continue",HostType.Excel,probe) && probe.Reads==reads,"Invalid checkpoint crossed native boundary");
        var batch=new OMNIX.Core.Agent.ExecutionPlan(); batch.Begin("batch",true);
        for(int segment=0;segment<3;segment++) {
            var chunk=new Newtonsoft.Json.Linq.JArray(); for(int i=0;i<12;i++)chunk.Add(PlanStep("s"+(segment*12+i)));
            var envelope=PlanEnvelope(chunk); if(segment>0)envelope["append"]=true;
            batch.Submit(envelope.ToString(),HostType.Excel);
        }
        bool over=false;try{batch.Submit(PlanEnvelope(new Newtonsoft.Json.Linq.JArray(PlanStep("extra")),true).ToString(),HostType.Excel);}catch(ArgumentException){over=true;}
        Check(over,"Segment bound exceeded");
        var cancellable=new OMNIX.Core.Agent.ExecutionPlan(); cancellable.Begin("write",true);
        cancellable.Submit(PlanEnvelope(new Newtonsoft.Json.Linq.JArray(PlanStep("check"))).ToString(),HostType.Excel);
        probe.Accept=true; int beforeChecks=probe.Reads;
        using(var cts=new CancellationTokenSource()) {
            try { WaitPumped(cancellable.AfterWriteAsync(probe,cts.Token,()=>cts.Cancel()),30000,"cancelled native verification"); throw new Exception("Cancelled native verification continued"); }
            catch(OperationCanceledException) {}
        }
        Check(probe.Reads==beforeChecks,"Cancellation during scope validation crossed native boundary");
        Check(WaitPumped(cancellable.AfterWriteAsync(probe,CancellationToken.None,()=>{}),30000,"native verification").Contains("PASSED") && cancellable.Complete,"Asynchronous native verification failed");
    }

    sealed class ContractHost : FakeHost, OMNIX.Core.Agent.IPlanVerificationHost {
        public bool Accept;
        public string CheckPostcondition(Newtonsoft.Json.Linq.JObject check) { return Accept && Writes > 0 ? null : "Native value mismatch"; }
    }
    sealed class ContractProvider : IProviderAdapter {
        public int Calls;
        public ProviderInfo Info { get; private set; }
        public ContractProvider() { Info=new ProviderInfo { Id="custom",DisplayName="Contract fixture",Kind=ProviderKind.Cloud,Vision=VisionSupport.No }; }
        public void Configure(ProviderCredentials credentials) {}
        public bool SupportsVisionNow() { return false; }
        public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct) { return Task.FromResult<IReadOnlyList<string>>(new string[0]); }
        public Task<bool> TestConnectionAsync(CancellationToken ct) { return Task.FromResult(true); }
        public Task<ChatResponse> SendAsync(ChatRequest request,Action<string> delta,CancellationToken ct) {
            Calls++;
            string name=null, args=null;
            if(Calls==1) {
                name=ToolNames.SubmitExecutionPlan;
                args="{\"steps\":[{\"id\":\"write\",\"tool\":\"write_to_cell\",\"args\":{\"address\":\"A1\",\"value\":1},\"checks\":[{\"kind\":\"cell_value\",\"sheet\":\"Sheet1\",\"address\":\"A1\",\"value\":1}]}]}";
            } else if(Calls==2) { name=ToolNames.WriteToCell; args="{\"address\":\"A1\",\"value\":1}"; }
            else if(Calls==3) { name=ToolNames.ReadDocumentMap; args="{}"; }
            if(name!=null) return Task.FromResult(new ChatResponse { ToolCalls=new List<ProviderToolCall> { new ProviderToolCall { Id="contract-"+Calls,Name=name,ArgumentsJson=args } } });
            return Task.FromResult(new ChatResponse { Text="Everything is complete." });
        }
    }
    sealed class PlanRecoveryProvider : IProviderAdapter {
        public int Calls; public bool ProtocolHint, PrematureWriteHint, PlanHint, CompletedPlanHint;
        public ProviderInfo Info {get {return new ProviderInfo {Id="custom",Kind=ProviderKind.Cloud,Vision=VisionSupport.No};}}
        public void Configure(ProviderCredentials c) {} public bool SupportsVisionNow(){return false;}
        public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct){return Task.FromResult<IReadOnlyList<string>>(new string[0]);}
        public Task<bool> TestConnectionAsync(CancellationToken ct){return Task.FromResult(true);}
        public Task<ChatResponse> SendAsync(ChatRequest request,Action<string> delta,CancellationToken ct) {
            Calls++;
            if(Calls==1) return Task.FromResult(new ChatResponse {Text="```omnix_tool\n{\"tool\":\"write_to_cell\",\"args\":[]}\n```"});
            if(Calls==2) {
                ProtocolHint=request.UserTurn.Text.Contains("JSON OBJECT");
                var encoded=new Newtonsoft.Json.Linq.JObject { {"tool","write_to_cell"},{"args",PlanStep("recovery")["args"].ToString(Newtonsoft.Json.Formatting.None)} };
                return Task.FromResult(new ChatResponse {Text="```omnix_tool\n"+encoded.ToString()+"\n```"});
            }
            if(Calls==3) {
                // Premature write was rejected not-started; the tool-result
                // turn itself must carry the state-specific next action.
                PrematureWriteHint=request.UserTurn.Text.Contains("NEXT ACTION: call submit_execution_plan BEFORE any write");
                return Task.FromResult(new ChatResponse {Text="I cannot execute this write."});
            }
            if(Calls==4) {
                PlanHint=request.UserTurn.Text.Contains("submit_execution_plan BEFORE any write") && !request.UserTurn.Text.Contains("write tool now");
                return Task.FromResult(new ChatResponse {ToolCalls=new List<ProviderToolCall>{new ProviderToolCall {Name=ToolNames.SubmitExecutionPlan,ArgumentsJson=PlanEnvelope(new Newtonsoft.Json.Linq.JArray(PlanStep("recovery"))).ToString()}}});
            }
            if(Calls==5) {
                // v0.2 self-execution: OMNIX already executed the accepted
                // plan itself, so recovery state is complete. The next
                // action must say report-without-repeating in BOTH the
                // system tail and the tool-result turn, and must NOT tell
                // the model to execute the step again. The write below is
                // the old habit; duplicate suppression must absorb it.
                CompletedPlanHint=request.SystemPrompt.Contains("OMNIX executed the accepted plan itself")
                    && request.SystemPrompt.Contains("without repeating writes")
                    && request.UserTurn.Text.Contains("NEXT ACTION: OMNIX executed the accepted plan itself")
                    && !request.SystemPrompt.Contains("execute exactly this next accepted step")
                    && !request.UserTurn.Text.Contains("execute exactly this next accepted step");
                return Task.FromResult(new ChatResponse {ToolCalls=new List<ProviderToolCall>{new ProviderToolCall {Name=ToolNames.WriteToCell,ArgumentsJson=PlanStep("recovery")["args"].ToString()}}});
            }
            return Task.FromResult(new ChatResponse {Text="Recovered and verified."});
        }
    }
    static void PlanRecoveryGatewayRegression() {
        var settings=SettingsManager.Instance.Settings; var providerId=settings.SelectedProviderId;
        var privacy=settings.Privacy; bool local=settings.PreferLocalWhenAvailable;
        try {
            settings.SelectedProviderId="custom"; settings.Models["custom"]="fixture-model"; settings.Privacy=PrivacyMode.CloudAllowed; settings.PreferLocalWhenAvailable=false;
            var registry=new ProviderRegistry(); var provider=new PlanRecoveryProvider();
            var providers=(List<IProviderAdapter>)typeof(ProviderRegistry).GetField("_providers",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(registry);
            providers.Clear(); providers.Add(provider);
            var host=new ContractHost {AllowWrites=true,Accept=true}; int previews=0;
            var executor=new ToolExecutor {WriteConfirmation = (preview, token) =>{previews++;return Task.FromResult(true);}};
            executor.Execution.Begin("Write one into A1",true);
            executor.Execution.PreviousCheckpoint=new string('x',60000);
            var budgeted=ChatRequestBudgeter.Apply(new ChatRequest {SystemPrompt=executor.Execution.Envelope(),UserTurn=new ChatTurn {Role=ChatRole.User,Text="Write one into A1"}});
            Check(budgeted.SystemPrompt.Length<=32768 && budgeted.SystemPrompt.Contains("submit_execution_plan BEFORE any write"),"Bounded system context dropped the required next action");
            executor.Execution.PreviousCheckpoint=null;
            var rejected=WaitPumped(executor.ExecuteAsync(new ToolCall {Name=ToolNames.WriteToCell,ArgumentsJson=PlanStep("recovery")["args"].ToString()},host),30000,"unplanned write rejection");
            Check(!rejected.Success && rejected.WriteNotStarted && host.Writes==0 && previews==0,"Unplanned write reached preview or was counted as a native failure");
            var gateway=new OMNIX.Core.AiGateway.AiGateway(registry);
            var result=WaitPumped(gateway.ChatAsync(new ChatRequest {UserTurn=new ChatTurn {Role=ChatRole.User,Text="Write one into A1"}},host,part=>{},executor,CancellationToken.None),60000,"gateway round");
            Check(provider.Calls==6 && provider.ProtocolHint && provider.PrematureWriteHint && provider.PlanHint && provider.CompletedPlanHint,"Contract recovery skipped the state-specific next action calls="+provider.Calls+" protocol="+provider.ProtocolHint+" premature="+provider.PrematureWriteHint+" plan="+provider.PlanHint+" completed="+provider.CompletedPlanHint);
            Check(host.Writes==1 && previews==1 && executor.Execution.Complete && result.Text=="Recovered and verified.","Malformed protocol or premature write prevented verified recovery, or repeated a write");
        } finally {settings.SelectedProviderId=providerId;settings.Privacy=privacy;settings.PreferLocalWhenAvailable=local;}
    }
    static void NativeContractGatewayRegression() {
        var settings=SettingsManager.Instance.Settings;
        var oldProvider=settings.SelectedProviderId; var oldPrivacy=settings.Privacy; bool oldLocal=settings.PreferLocalWhenAvailable;
        try {
            settings.SelectedProviderId="custom"; settings.Models["custom"]="fixture-model"; settings.Privacy=PrivacyMode.CloudAllowed; settings.PreferLocalWhenAvailable=false;
            foreach(bool accept in new[]{false,true}) {
                var registry=new ProviderRegistry(); var provider=new ContractProvider();
                var providers=(List<IProviderAdapter>)typeof(ProviderRegistry).GetField("_providers",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(registry);
                providers.Clear(); providers.Add(provider);
                var gateway=new OMNIX.Core.AiGateway.AiGateway(registry);
                var host=new ContractHost { AllowWrites=true,Accept=accept };
                var executor=new ToolExecutor { WriteConfirmation = (preview, token) =>Task.FromResult(true) };
                var result=WaitPumped(gateway.ChatAsync(new ChatRequest { UserTurn=new ChatTurn {Role=ChatRole.User,Text="Write one into A1"}},host,part=>{},executor,CancellationToken.None),60000,"gateway round");
                Check(host.Writes==1,"Contract path repeated or skipped mutation");
                Check(executor.Execution.Complete==accept,"Gateway ignored native acceptance state");
                Check((result.Text=="Everything is complete.")==accept,"Unrelated document read falsely verified the execution plan");
            }
        } finally { settings.SelectedProviderId=oldProvider;settings.Privacy=oldPrivacy;settings.PreferLocalWhenAvailable=oldLocal; }
    }

    sealed class SegmentProvider : IProviderAdapter {
        public bool Progress; public int Calls;
        public readonly Stopwatch Watch=Stopwatch.StartNew();
        public ProviderInfo Info {get {return new ProviderInfo {Id="custom",DisplayName="Segment fixture",Kind=ProviderKind.Cloud,Vision=VisionSupport.No};}}
        public void Configure(ProviderCredentials c) {} public bool SupportsVisionNow(){return false;}
        public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct){return Task.FromResult<IReadOnlyList<string>>(new string[0]);}
        public Task<bool> TestConnectionAsync(CancellationToken ct){return Task.FromResult(true);}
        public Task<ChatResponse> SendAsync(ChatRequest request,Action<string> delta,CancellationToken ct) {
            // Filler must isolate the 24-round segment gate. Read-tool
            // filler cannot: the alignment guard (correctly) stops a
            // no-progress read loop at call 9 (directive at 6 same-tool
            // reads, two guided intercepts, then exhausted) long before
            // round 24 in both arms, masking the segment boundary.
            // verify_execution_plan is exempt from both the alignment
            // guard and the duplicate breaker by design and is
            // deterministic: no plan -> honest failure text, completed
            // plan -> re-verified, never a write either way.
            Calls++; if(Calls%4==0){Console.WriteLine("SEGMENT progress="+(Progress?"yes":"no")+" calls="+Calls+" elapsed-ms="+Watch.ElapsedMilliseconds);Console.Out.Flush();} string tool=ToolNames.VerifyExecutionPlan, args="{}";
            if(Progress && Calls==1) {tool=ToolNames.SubmitExecutionPlan;args=PlanEnvelope(new Newtonsoft.Json.Linq.JArray(PlanStep("one"))).ToString();}
            else if(Progress && Calls==2){tool=ToolNames.WriteToCell;args=PlanStep("one")["args"].ToString();}
            if(Progress && Calls==26)return Task.FromResult(new ChatResponse {Text="Finished after checkpoint."});
            return Task.FromResult(new ChatResponse {ToolCalls=new List<ProviderToolCall>{new ProviderToolCall {Id="segment-"+Calls,Name=tool,ArgumentsJson=args}}});
        }
    }
    static void SegmentGatewayRegression() {
        var settings=SettingsManager.Instance.Settings; var providerId=settings.SelectedProviderId;
        var privacy=settings.Privacy; bool local=settings.PreferLocalWhenAvailable;
        int oldDelay=settings.ExecutionStepDelayMs; bool oldTeaching=settings.ExecutionTeachingMode;
        try {
            // 50 full gateway rounds (24+26) is this harness's longest
            // fixture: pin instant pace (a persisted teaching/delay
            // setting must not pace every filler call). Each arm waits
            // progress-aware (90s stall / 240s absolute cap): fixed caps
            // false-failed slow-but-advancing runners at 60s (CI round
            // 13) and 100s (PR226, call 16 at 83.8s); the segment
            // assertions themselves are unchanged.
            settings.ExecutionStepDelayMs=0; settings.ExecutionTeachingMode=false;
            settings.SelectedProviderId="custom"; settings.Models["custom"]="fixture-model"; settings.Privacy=PrivacyMode.CloudAllowed; settings.PreferLocalWhenAvailable=false;
            foreach(bool progress in new[]{false,true}) {
                var registry=new ProviderRegistry();var provider=new SegmentProvider {Progress=progress};
                var providers=(List<IProviderAdapter>)typeof(ProviderRegistry).GetField("_providers",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(registry);
                providers.Clear();providers.Add(provider);
                var gateway=new OMNIX.Core.AiGateway.AiGateway(registry);
                var host=new ContractHost {AllowWrites=true,Accept=true};
                var executor=new ToolExecutor {WriteConfirmation = (preview, token) =>Task.FromResult(true)};
                // Run the arm on the threadpool, not the WPF
                // dispatcher: 24-26 rounds of ConfigureAwait(true)
                // continuations queued behind layout/timer work from
                // earlier ChatView phases starved the no-progress arm
                // past 100s in CI round 14 (progress arm markers show
                // the rounds themselves are cheap). The fixture host
                // is not a visible Office host and no UI observer is
                // wired, so nothing here needs dispatcher affinity;
                // WaitPumped still pumps the UI while waiting. The
                // timeout name no longer snapshots provider.Calls at
                // call time (always ~0, misleading); SEGMENT markers
                // carry the live call count and elapsed time.
                var armTask=Task.Run(()=>gateway.ChatAsync(new ChatRequest {UserTurn=new ChatTurn {Role=ChatRole.User,Text="Write one into A1"}},host,part=>{},executor,CancellationToken.None));
                var result=WaitPumpedProgress(armTask,()=>provider.Calls,90000,240000,"segment gateway round progress="+progress);
                Check(provider.Calls==(progress?26:24),"Segments must continue only with native verified progress: progress="+progress+" calls="+provider.Calls+" expected="+(progress?26:24)+" verified="+executor.Execution.VerifiedStepCount+" writes="+host.Writes+" text="+(result.Text??""));
                Check(host.Writes==(progress?1:0),"Segment continuation repeated a write: progress="+progress+" writes="+host.Writes+" calls="+provider.Calls);
                Check((result.Text=="Finished after checkpoint.")==progress,"No-progress loop falsely completed: progress="+progress+" calls="+provider.Calls+" text="+(result.Text??""));
            }
        } finally {settings.SelectedProviderId=providerId;settings.Privacy=privacy;settings.PreferLocalWhenAvailable=local;settings.ExecutionStepDelayMs=oldDelay;settings.ExecutionTeachingMode=oldTeaching;}
    }

    sealed class TextProtocolProvider : IProviderAdapter {
        public int Calls;
        public ProviderInfo Info { get { return new ProviderInfo {Id="custom",Kind=ProviderKind.Cloud,Vision=VisionSupport.No}; } }
        public void Configure(ProviderCredentials c) {}
        public bool SupportsVisionNow() { return false; }
        public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct) { return Task.FromResult<IReadOnlyList<string>>(new string[0]); }
        public Task<bool> TestConnectionAsync(CancellationToken ct) { return Task.FromResult(true); }
        public Task<ChatResponse> SendAsync(ChatRequest r,Action<string> delta,CancellationToken ct) {
            Calls++;
            return Task.FromResult(new ChatResponse {Text="<tool_call>omnix_tool {\"tool\":\"read_office_access\",\"args\":{}}</tool_call>"});
        }
    }

    static void ModelEvidenceRegression() {
        var probeSettings=SettingsManager.Instance.Settings;
        var probeOldPrivacy=probeSettings.Privacy; probeSettings.Privacy=PrivacyMode.CloudAllowed;
        var probeProvider = new TextProtocolProvider();
        var probeMethod = typeof(ProviderDiagnostics).GetMethod("ProbeModelCoreAsync",BindingFlags.Static|BindingFlags.NonPublic);
        // BaseUrl required: blank displayed endpoint for custom is
        // rejected before Configure/SendAsync, so the fixture
        // would never be reached.
        var probeTask = (Task)probeMethod.Invoke(null,new object[]{probeProvider,new ProviderCredentials {Model="probe-model",BaseUrl="https://example.invalid/v1"}, "probe-model",CancellationToken.None});
        WaitPumpedTask(probeTask,30000,"tool-calling probe");
        var probe = (ModelVerificationResult)probeTask.GetType().GetProperty("Result").GetValue(probeTask,null);
        Check(probeProvider.Calls==1 && probe.Working && probe.ToolTransport=="text-fallback","One-probe text-protocol fallback was not verified");
        probeSettings.Privacy=probeOldPrivacy;
        var c=new ProviderCredentials { Model="CaseModel",BaseUrl="https://example.invalid/v1",ApiType="OpenAI",ApiKey="fixture-key" };
        var failed=new ModelVerificationResult { ModelId=c.Model,State=ModelVerificationState.TextOnly };
        ModelCapabilityEvidence.Record("custom",c,failed);
        Check(ModelCapabilityEvidence.BlocksOfficeActions("custom",c),"Known text-only model still allowed to act");
        foreach(var changed in new[]{
            new ProviderCredentials { Model="casemodel",BaseUrl=c.BaseUrl,ApiType=c.ApiType,ApiKey=c.ApiKey },
            new ProviderCredentials { Model=c.Model,BaseUrl=c.BaseUrl+"/other",ApiType=c.ApiType,ApiKey=c.ApiKey },
            new ProviderCredentials { Model=c.Model,BaseUrl=c.BaseUrl,ApiType="Anthropic",ApiKey=c.ApiKey },
            new ProviderCredentials { Model=c.Model,BaseUrl=c.BaseUrl,ApiType=c.ApiType,ApiKey="different-key" }})
            Check(!ModelCapabilityEvidence.BlocksOfficeActions("custom",changed),"Evidence leaked between model/endpoint/protocol/key configurations");
        Check(!ModelCapabilityEvidence.BlocksOfficeActions("other",c),"Evidence leaked between providers");
        ModelCapabilityEvidence.Record("custom",c,new ModelVerificationResult {ModelId=c.Model,State=ModelVerificationState.Working,ToolCallingVerified=true});
        Check(!ModelCapabilityEvidence.BlocksOfficeActions("custom",c),"Successful retest failed to clear negative evidence");
        ModelCapabilityEvidence.Record("custom",c,new ModelVerificationResult {ModelId=c.Model,State=ModelVerificationState.Working,ToolCallingVerified=true,ToolTransport="text-fallback"});
        Check(ModelCapabilityEvidence.PrefersTextProtocol("custom",c),"Verified fallback transport was discarded");
        var settings=SettingsManager.Instance.Settings;
        var oldProvider=settings.SelectedProviderId; var oldPrivacy=settings.Privacy; bool oldLocal=settings.PreferLocalWhenAvailable;
        try {
            settings.SelectedProviderId="custom"; settings.Models["custom"]="fixture-model"; settings.Privacy=PrivacyMode.CloudAllowed;settings.PreferLocalWhenAvailable=false;
            var registry=new ProviderRegistry();var provider=new NoReadbackProvider();
            var providers=(List<IProviderAdapter>)typeof(ProviderRegistry).GetField("_providers",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(registry);
            providers.Clear();providers.Add(provider);
            var gateway=new OMNIX.Core.AiGateway.AiGateway(registry);
            var credentials=gateway.Router.BuildCredentials("custom");
            ModelCapabilityEvidence.Record("custom",credentials,new ModelVerificationResult {ModelId=credentials.Model,State=ModelVerificationState.TextOnly});
            var host=new FakeHost {AllowWrites=true};
            var executor=new ToolExecutor {WriteConfirmation = (preview, token) =>Task.FromResult(true)};
            var response=WaitPumped(gateway.ChatAsync(new ChatRequest {UserTurn=new ChatTurn {Role=ChatRole.User,Text="Write a table into Excel"}},host,part=>{},executor,CancellationToken.None),60000,"gateway round");
            Check(provider.Calls>=1 && host.Writes==1,"Every-model text protocol did not execute confirmed mutation");
            response=WaitPumped(gateway.ChatAsync(new ChatRequest {UserTurn=new ChatTurn {Role=ChatRole.User,Text="Hello"}},host,part=>{},executor,CancellationToken.None),60000,"gateway round");
            Check(host.Writes==1,"Text chat response bypassed action guard with an unsolicited write");
            ModelCapabilityEvidence.Record("custom",credentials,new ModelVerificationResult {ModelId=credentials.Model,State=ModelVerificationState.Working,ToolCallingVerified=true});
        } finally {settings.SelectedProviderId=oldProvider;settings.Privacy=oldPrivacy;settings.PreferLocalWhenAvailable=oldLocal;}
        Check(OMNIX.Core.Reference.OfficeReference.Search("Word","table").Contains("table.insert"),"Word reference omitted implemented table tools");
        Check(OMNIX.Core.Reference.OfficeReference.Search("PowerPoint","shape").Contains("shape.add"),"PowerPoint reference omitted implemented shapes");
        Check(OMNIX.Core.Reference.OfficeReference.Search("Excel","SUM").Contains("SUM"),"Excel function reference disappeared");
    }

    static void NativeGatewayRegression() {
        var settings=SettingsManager.Instance.Settings;
        var oldProvider=settings.SelectedProviderId; var oldPrivacy=settings.Privacy; bool oldLocal=settings.PreferLocalWhenAvailable;
        try {
            settings.SelectedProviderId="custom"; settings.Models["custom"]="fixture-model"; settings.Privacy=PrivacyMode.CloudAllowed; settings.PreferLocalWhenAvailable=false;
            var registry=new ProviderRegistry(); var provider=new NativeWriteProvider();
            var providers=(System.Collections.Generic.List<IProviderAdapter>)typeof(ProviderRegistry).GetField("_providers",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(registry);
            providers.Clear(); providers.Add(provider);
            var gateway=new OMNIX.Core.AiGateway.AiGateway(registry);
            var host=new FakeHost { AllowWrites=true };
            int confirmations=0;
            var executor=new ToolExecutor { WriteConfirmation = (preview, token) => { confirmations++; return Task.FromResult(true); } };
            var result=WaitPumped(gateway.ChatAsync(new ChatRequest { UserTurn=new ChatTurn { Role=ChatRole.User,Text="Create a test table" } },
                host,part=>{},executor,CancellationToken.None),60000,"gateway round");
            Check(provider.Calls==3,"Native tool response did not require read-back before final provider turn");
            Check(confirmations==1 && host.Writes==1,"Native tool call with empty text was not executed through confirmation: confirmations="+confirmations+" writes="+host.Writes+" calls="+provider.Calls+" result="+(result.Text??""));
            Check(host.Reads>=2,"Latest write was not read back after execution");
            Check(result.Text=="Verified completed","Native tool loop did not return final answer after read-back");
        } finally { settings.SelectedProviderId=oldProvider; settings.Privacy=oldPrivacy; settings.PreferLocalWhenAvailable=oldLocal; }
    }

    static void VerificationEnforcementRegression() {
        var settings=SettingsManager.Instance.Settings;
        var oldProvider=settings.SelectedProviderId; var oldPrivacy=settings.Privacy; bool oldLocal=settings.PreferLocalWhenAvailable;
        try {
            settings.SelectedProviderId="custom"; settings.Models["custom"]="fixture-model"; settings.Privacy=PrivacyMode.CloudAllowed; settings.PreferLocalWhenAvailable=false;
            var registry=new ProviderRegistry(); var provider=new NoReadbackProvider();
            var providers=(System.Collections.Generic.List<IProviderAdapter>)typeof(ProviderRegistry).GetField("_providers",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(registry);
            providers.Clear(); providers.Add(provider);
            var gateway=new OMNIX.Core.AiGateway.AiGateway(registry);
            var host=new FakeHost { AllowWrites=true }; int confirmations=0;
            var executor=new ToolExecutor { WriteConfirmation = (preview, token) => { confirmations++; return Task.FromResult(true); } };
            var result=WaitPumped(gateway.ChatAsync(new ChatRequest { UserTurn=new ChatTurn { Role=ChatRole.User,Text="Write done into A1 in this Excel file" } },host,part=>{},executor,CancellationToken.None),60000,"gateway round");
            Check(confirmations==1 && host.Writes==1,"Verification enforcement repeated or skipped the approved write: confirmations="+confirmations+" writes="+host.Writes+" calls="+provider.Calls+" result="+(result.Text??""));
            Check(provider.Calls==4,"Verification enforcement did not perform bounded repair attempts: calls="+provider.Calls+" writes="+host.Writes+" reads="+host.Reads+" result="+(result.Text??""));
            Check(result.Text.Contains("could not be verified") || result.Text.Contains("runtime stopped safely"),"Unverified write was incorrectly reported as completed: calls="+provider.Calls+" result="+(result.Text??""));
        } finally { settings.SelectedProviderId=oldProvider; settings.Privacy=oldPrivacy; settings.PreferLocalWhenAvailable=oldLocal; }
    }

    static void AccessRecoveryRegression() {
        var settings=SettingsManager.Instance.Settings;
        var oldProvider=settings.SelectedProviderId; var oldPrivacy=settings.Privacy; bool oldLocal=settings.PreferLocalWhenAvailable;
        try {
            settings.SelectedProviderId="custom"; settings.Models["custom"]="fixture-model"; settings.Privacy=PrivacyMode.CloudAllowed; settings.PreferLocalWhenAvailable=false;
            foreach(bool cancel in new[]{false,true}) {
                var registry=new ProviderRegistry(); var provider=new AccessProvider { CancelScenario=cancel };
                var providers=(System.Collections.Generic.List<IProviderAdapter>)typeof(ProviderRegistry).GetField("_providers",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(registry);
                providers.Clear(); providers.Add(provider);
                var gateway=new OMNIX.Core.AiGateway.AiGateway(registry);
                var host=new FakeHost { AllowWrites=true }; int confirmations=0;
                var executor=new ToolExecutor { WriteConfirmation = (preview, token) => { confirmations++; return Task.FromResult(!cancel); } };
                var result=WaitPumped(gateway.ChatAsync(new ChatRequest { UserTurn=new ChatTurn { Role=ChatRole.User,Text="Create a test table" } },host,part=>{},executor,CancellationToken.None),60000,"gateway round");
                Check(confirmations==1 && host.Writes==(cancel ? 0 : 1),"Recovery bypassed confirmation or failed to execute approved write: cancel="+cancel+" confirmations="+confirmations+" writes="+host.Writes+" calls="+provider.Calls+" result="+(result.Text??""));
                Check(provider.Calls==(cancel ? 2 : 4),"Recovery retried cancelled write or skipped required read-back");
                if(!cancel) {
                    Check(host.Reads>=2,"Recovery path did not read back the successful write");
                    Check(result.Text=="Verified completed","Gateway did not return corrected final answer after verification");
                }
            }
        } finally { settings.SelectedProviderId=oldProvider; settings.Privacy=oldPrivacy; settings.PreferLocalWhenAvailable=oldLocal; }
    }
    static void OperationProgressRegression() {
        var phases=new List<string>(); var host=new FakeHost();
        var executor=new ToolExecutor { OperationProgress=(operation,phase)=>phases.Add(phase) };
        var call=new ToolCall {Name=ToolNames.ReadDocumentMap,ArgumentsJson="{}"};
        Check(WaitPumped(executor.ExecuteAsync(call,host),30000,"progress read").Success,"Read failed with progress observer");
        Check(string.Join(",",phases)=="inspect,complete","Read progress must follow actual execution");
        phases.Clear(); call.ArgumentsJson="{\"offset\":-1}";
        Check(!WaitPumped(executor.ExecuteAsync(call,host),30000,"invalid progress read").Success,"Invalid read accepted");
        Check(string.Join(",",phases)=="inspect,failed","Failure was displayed as successful");
        int reads=host.Reads;
        using(var cts=new CancellationTokenSource()) {
            executor.OperationProgress=(operation,phase)=>{ if(phase=="inspect") cts.Cancel(); };
            call.ArgumentsJson="{}";
            try { WaitPumped(executor.ExecuteAsync(call,host,cts.Token),30000,"cancelled operation"); throw new Exception("Cancelled operation ran"); }
            catch(OperationCanceledException) {}
        }
        Check(host.Reads==reads,"Cancellation after progress crossed host boundary");
        executor.OperationProgress=(operation,phase)=>{ throw new InvalidOperationException("UI observer unavailable"); };
        Check(WaitPumped(executor.ExecuteAsync(call,host),30000,"observer-failure read").Success,"UI observer failure broke real operation");
        string language=SettingsManager.Instance.Settings.UiLanguage;
        SettingsManager.Instance.Settings.UiLanguage="en";
        var view=new OMNIX.Core.Ui.ChatView(); view.SetBusy(true);
        for(int i=0;i<500;i++) view.ShowOperation("read_selection_"+i,"inspect");
        var historyField=typeof(OMNIX.Core.Ui.ChatView).GetField("_operationHistory",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance);
        var history=(System.Collections.Generic.Queue<string>)historyField.GetValue(view);
        // Internal history bounded at 400; chat shows seconds only.
        Check(history.Count==400,"Internal operation history must be bounded at 400");
        view.ShowOperation("read_selection","failed");
        // While busy elapsed seconds stay through per-tool terminal
        // phases; they clear only at request end. No status line.
        Check(view.FindName("ExecutionText")==null && ((System.Windows.Controls.TextBlock)view.FindName("ExecutionElapsed")).Text.EndsWith("s"),"Failed phase must keep elapsed seconds only");
        view.SetBusy(false); int endedCount=history.Count; view.ShowOperation("late","apply");
        Check(history.Count==endedCount,"Late progress changed finished request");
        view.SetBusy(true); Check(history.Count==0,"New request retained old operation history");
        view.ShowOperation("request","waiting"); view.SetBusy(false);
        Check(((System.Windows.Controls.TextBlock)view.FindName("ExecutionElapsed")).Text.Length==0,"Completed request still displayed elapsed seconds");
        // Whole terminal-state class: every ending erases elapsed
        // seconds from the composer, and late progress/provider
        // updates cannot resurrect them. No status line ever.
        foreach(string terminal in new[]{"complete","failed","cancelled","timeout","incomplete"}) {
            view.SetBusy(true);
            view.SetExecutionProvider("Kilo Gateway","model-x");
            view.ShowOperation("request","provider_request_sent");
            var waitingElapsed=(System.Windows.Controls.TextBlock)view.FindName("ExecutionElapsed");
            Check(waitingElapsed.Text.EndsWith("s") && view.FindName("ExecutionText")==null,"Chat must show elapsed seconds only: "+terminal+" text="+waitingElapsed.Text);
            Check(waitingElapsed.ToolTip==null,"Elapsed seconds must have no provider/other text: "+terminal);
            view.ShowOperation("request",terminal);
            Check(((System.Windows.Controls.TextBlock)view.FindName("ExecutionElapsed")).Text.EndsWith("s"),"Terminal phase blanked elapsed seconds while busy: "+terminal);
            var terminalElapsed=(System.Windows.Controls.TextBlock)view.FindName("ExecutionElapsed");
            Check(!terminalElapsed.Text.Contains("Kilo Gateway") && (terminalElapsed.ToolTip==null || !terminalElapsed.ToolTip.ToString().Contains("Kilo Gateway")),"Terminal phase kept provider label: "+terminal);
            view.SetBusy(false);
            Check(view.FindName("ExecutionText")==null,"Request end kept status text: "+terminal);
            Check(((System.Windows.Controls.TextBlock)view.FindName("ExecutionElapsed")).Text.Length==0,"Request end kept elapsed text: "+terminal);
            Check(view.FindName("ExecutionStillWaiting")==null,"Still-waiting element must not exist: "+terminal);
            Check(((System.Windows.Controls.Grid)view.FindName("ComposerStatusRow")).Visibility==Visibility.Collapsed,"Request end kept elapsed row visible: "+terminal);
            view.ShowOperation("request","waiting");
            view.SetExecutionProvider("Kilo Gateway","model-x");
            Check(((System.Windows.Controls.TextBlock)view.FindName("ExecutionElapsed")).Text.Length==0,"Late progress resurrected elapsed seconds: "+terminal);
        }
        SettingsManager.Instance.Settings.UiLanguage=language;
    }
    static void CapabilityRegression() {
        var host=new FakeHost(); var executor=new ToolExecutor();
        var accessCall = new ToolCall { Name=ToolNames.ReadOfficeAccess, ArgumentsJson="{}" };
        var accessResult = WaitPumped(executor.ExecuteAsync(accessCall,host),30000,"access probe");
        Check(accessResult.Success && accessResult.ContentForModel.Contains("confirmationHandlerAvailable=False") && host.AccessReads==1,"Access probe must disclose missing confirmation handler");
        executor.WriteConfirmation = (preview, token) => Task.FromResult(true);
        Check(WaitPumped(executor.ExecuteAsync(accessCall,host),30000,"access probe with confirmation").ContentForModel.Contains("confirmationHandlerAvailable=True"),"Access probe did not reflect available confirmation");
        executor.RequestScopeValidator = () => false;
        try { WaitPumped(executor.ExecuteAsync(accessCall,host),30000,"stale access probe"); throw new Exception("Stale access probe allowed"); } catch(OperationCanceledException) {}
        Check(host.AccessReads==2,"Access probe crossed stale document boundary");
        executor.RequestScopeValidator = () => true;
        var claim = typeof(OMNIX.Core.AiGateway.AiGateway).GetMethod("IsUnsupportedAccessClaim",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static);
        Check((bool)claim.Invoke(null,new object[]{"\u062f\u0633\u062a\u0631\u0633\u06cc \u0646\u0648\u0634\u062a\u0646 \u0628\u0647 \u0641\u0627\u06cc\u0644 \u0641\u0639\u0627\u0644 \u062f\u0631 \u0627\u06cc\u0646 \u0646\u0634\u0633\u062a \u062f\u0631 \u062f\u0633\u062a\u0631\u0633 \u0646\u06cc\u0633\u062a"}),"Reported Persian access denial not recognized");
        Check((bool)claim.Invoke(null,new object[]{"Write access is unavailable"}),"English access denial not recognized");
        Check(!(bool)claim.Invoke(null,new object[]{"The table was created"}),"Normal answer misclassified as denial");
        var detector=typeof(OMNIX.Core.AiGateway.AiGateway).Assembly.GetType("OMNIX.Core.Tools.MutationIntentDetector",true);
        var detect=detector.GetMethod("IsLikelyMutation",BindingFlags.Public|BindingFlags.Static);
        Check((bool)detect.Invoke(null,new object[]{"در فایل اکسل شیت محصولات را بساز ولی اطلاعات قبلی را حذف نکن"}),"Persian build intent was not enforced");
        Check(!(bool)detect.Invoke(null,new object[]{"فقط بررسی کن، هیچ تغییری نده"}),"Read-only Persian request misclassified as mutation");
        Check(ToolNames.Normalize("omnix.write_to_cell")==ToolNames.WriteToCell && ToolNames.Normalize("write-to-cell")==ToolNames.WriteToCell,"Tool namespace normalization failed");
        var map=new ToolCall { Name=ToolNames.ReadDocumentMap,ArgumentsJson="{\"offset\":20}" };
        Check(WaitPumped(executor.ExecuteAsync(map,host),30000,"map navigation").Success && host.Reads==1,"Map navigation failed");
        var section=new ToolCall { Name=ToolNames.ReadDocumentSection,ArgumentsJson="{}" };
        Check(WaitPumped(executor.ExecuteAsync(section,host),30000,"section navigation").Success && host.Reads==2,"Section navigation failed");
        executor.RequestScopeValidator=()=>false;
        try { WaitPumped(executor.ExecuteAsync(section,host),30000,"stale navigation"); throw new Exception("Stale navigation was allowed"); }
        catch(OperationCanceledException) {}
        Check(host.Reads==2,"Stale request read another document");
        executor.RequestScopeValidator=()=>true;
        map.ArgumentsJson="{\"offset\":-1}";
        Check(!WaitPumped(executor.ExecuteAsync(map,host),30000,"invalid offset").Success && host.Reads==2,"Invalid offset crossed host boundary");
        string valid="{\"sheet\":\"Products\",\"headers\":[\"ID\",\"Price\"],\"rows\":[[\"001\",12.5]]}";
        Check(ExcelTableBuilder.ValidatePlan(valid)!=null,"Valid table rejected");
        string typed="{\"sheet\":\"Report\",\"uniqueName\":true,\"headers\":[\"Formula\",\"Date\"],\"rows\":[[{\"formula\":\"=1+1\",\"numberFormat\":\"0\"},{\"date\":\"2026-09-21\"}]]}";
        Check(ExcelTableBuilder.ValidatePlan(typed)!=null,"Typed formula/date table rejected");
        bool badTypedRejected=false; try { ExcelTableBuilder.ValidatePlan(typed.Replace("=1+1","1+1")); } catch { badTypedRejected=true; }
        Check(badTypedRejected,"Non-formula typed cell accepted");
        foreach(string invalid in new[]{valid.Replace("Products","Bad/Name"),valid.Replace("Price","ID"),valid.Replace("12.5]","12.5,4]"),"{}",new string('x',32001)}) {
            bool rejected=false; try { ExcelTableBuilder.ValidatePlan(invalid); } catch { rejected=true; }
            Check(rejected,"Invalid table plan accepted");
        }
        var mixed=Newtonsoft.Json.Linq.JObject.Parse("{\"sheet\":\"Mixed\",\"headers\":[\"ID\",\"Number\",\"Bool\",\"Date\",\"Formula\",\"Empty\"],\"rows\":[[\"001\",12.5,false,{\"date\":\"2026-10-06\"},{\"formula\":\"=1+1\"},null],[\"002\",0,true,{\"date\":\"2026-10-06\"},{\"formula\":\"=3+2\"},null]]}");
        var batches=ExcelCellBatch.Build(mixed);
        Check(batches.Count==6,"Homogeneous mixed columns were not batched");
        Check(batches[0].NumberFormat=="@" && !batches[0].IsFormula,"Identifiers lost literal text semantics");
        double date=new DateTime(2026,10,6).ToOADate();
        object[,] values={{"001",12.5,false,date,2.0,null},{"002",0.0,true,date,5.0,null}};
        object[,] formulas={{"001",12.5,false,date,"=1+1",null},{"002",0.0,true,date,"=3+2",null}};
        ExcelCellBatch.Verify(mixed,values,formulas,b=>b.IsFormula);
        var comValues=Array.CreateInstance(typeof(object),new[]{2,6},new[]{1,1});
        var comFormulas=Array.CreateInstance(typeof(object),new[]{2,6},new[]{1,1});
        for(int y=0;y<2;y++)for(int x=0;x<6;x++){comValues.SetValue(values[y,x],y+1,x+1);comFormulas.SetValue(formulas[y,x],y+1,x+1);}
        ExcelCellBatch.Verify(mixed,comValues,comFormulas,b=>b.IsFormula);
        values[0,1]="12.5";
        bool numericText=false;try{ExcelCellBatch.Verify(mixed,values,formulas,b=>b.IsFormula);}catch(InvalidOperationException){numericText=true;}
        Check(numericText,"Numeric text was accepted as a real number in batch read-back"); values[0,1]=12.5;
        bool lostFormula=false;try{ExcelCellBatch.Verify(mixed,values,formulas,b=>false);}catch(InvalidOperationException){lostFormula=true;}
        Check(lostFormula,"Literal formula text was accepted as a native formula");
        bool badDimensions=false;try{ExcelCellBatch.Verify(mixed,new object[1,6],formulas,b=>b.IsFormula);}catch(InvalidOperationException){badDimensions=true;}
        Check(badDimensions,"Partial Office read-back was accepted as full data");
        var large=new Newtonsoft.Json.Linq.JObject(); large["sheet"]="Large";
        var largeHeaders=new Newtonsoft.Json.Linq.JArray();for(int i=0;i<10;i++)largeHeaders.Add("C"+i);large["headers"]=largeHeaders;
        var largeRows=new Newtonsoft.Json.Linq.JArray();for(int y=0;y<50;y++){var row=new Newtonsoft.Json.Linq.JArray();for(int x=0;x<10;x++)row.Add(y*10+x);largeRows.Add(row);}large["rows"]=largeRows;
        Check(ExcelCellBatch.Build(large).Count==10,"500 numeric cells require more than ten writes");
        Check(ExcelCellBatch.MatrixCell(42.0,0,0,1,1).Equals(42.0),"Single-cell scalar read-back rejected");
        string prompt=SystemPromptBuilder.Build(host,host.ReadContext());
        // Prompt slimming (b27af40c, 16.7k -> 9.9k) removed the old
        // "RUNTIME IDENTITY" heading; identity is now the opening
        // line plus ACTIVE OFFICE HOST / MEASURED OFFICE ACCESS.
        // Pin those current literals, not the removed heading --
        // the stale pin failed CapabilityRegression on Windows CI
        // after the RunAsync overload fix let the harness reach it.
        Check(prompt.Contains("You are OMNIX, an AI assistant embedded in Microsoft Office") && prompt.Contains("ACTIVE OFFICE HOST: Excel") &&
              prompt.Contains("MEASURED OFFICE ACCESS:") &&
              prompt.Contains("read_document_section") && prompt.Contains("create_data_table") &&
              prompt.Contains("format_range"),"Professional host capabilities/runtime identity missing from prompt");
        Check(ToolNames.IsWhitelisted(ToolNames.FormatRange) && ToolNames.IsWriteTool(ToolNames.FormatRange),"format_range must remain inside confirmed write boundary");
        Check(ToolNames.IsWhitelisted(ToolNames.ListOfficeCapabilities) && !ToolNames.IsWriteTool(ToolNames.ListOfficeCapabilities),"capability discovery must be read-only");
        Check(ToolNames.IsWhitelisted(ToolNames.ExecuteOfficeCapability) && ToolNames.IsWriteTool(ToolNames.ExecuteOfficeCapability),"capability execution must remain inside confirmed write boundary");
        Check(ToolNames.IsWhitelisted(ToolNames.BuildDatabase) && ToolNames.IsWriteTool(ToolNames.BuildDatabase),"build_database must remain inside confirmed write boundary");
        Check(OfficeCapabilityRegistry.ForHost(HostType.Excel).Count >= 85,"Excel capability catalog is unexpectedly narrow");
        Check(OfficeCapabilityRegistry.ForHost(HostType.Word).Count >= 64,"Word capability catalog is unexpectedly narrow");
        Check(OfficeCapabilityRegistry.ForHost(HostType.PowerPoint).Count >= 51,"PowerPoint capability catalog is unexpectedly narrow");
        Check(OfficeCapabilityRegistry.Search(HostType.Excel,"chart",0).Contains("chart.create") &&
              OfficeCapabilityRegistry.Search(HostType.Excel,"chart",0).Contains("chart.source") &&
              OfficeCapabilityRegistry.Search(HostType.Excel,"conditional",0).Contains("conditional.formula"),"Excel advanced capability discovery failed");
        Check(OfficeCapabilityRegistry.Search(HostType.Word,"review",0).Contains("review.track_changes") &&
              OfficeCapabilityRegistry.Search(HostType.Word,"content",0).Contains("content_control.add") &&
              OfficeCapabilityRegistry.Search(HostType.Word,"highlight",0).Contains("selection.highlight"),"Word advanced capability discovery failed");
        Check(OfficeCapabilityRegistry.Search(HostType.PowerPoint,"animation",0).Contains("animation.fade") &&
              OfficeCapabilityRegistry.Search(HostType.PowerPoint,"table",0).Contains("table.cell_format") &&
              OfficeCapabilityRegistry.Search(HostType.PowerPoint,"margins",0).Contains("text.margins"),"PowerPoint advanced capability discovery failed");
        Check(prompt.Contains("list_office_capabilities") && prompt.Contains("execute_office_capability"),"Capability engine missing from model prompt");
        Check(!prompt.Contains("rewrite_selected_text {text}"),"Foreign host write tool advertised");
        using(var controller=new WorkspaceController(host,new ChatHistoryStore())) {
            var method=typeof(WorkspaceController).GetMethod("RunOnUiThread",BindingFlags.Instance|BindingFlags.NonPublic).MakeGenericMethod(typeof(bool));
            int uiThread=Thread.CurrentThread.ManagedThreadId;
            Func<bool> action=()=>Thread.CurrentThread.ManagedThreadId==uiThread;
            var same=(Task<bool>)method.Invoke(controller,new object[]{action});
            Check(WaitPumped(same,10000,"pane UI callback"),"Office pane UI callback failed without Application.Current");
            var background=Task.Run(async ()=> await (Task<bool>)method.Invoke(controller,new object[]{action}));
            var deadline=Stopwatch.StartNew();
            while(!background.IsCompleted && deadline.ElapsedMilliseconds<30000) {
                PumpBriefly();
            }
            Check(background.IsCompleted && WaitPumped(background,10000,"background pane callback"),"Background callback missed pane dispatcher");
        }
    }
    // Loopback fixture server with bind retry: picking a free port
    // with TcpListener, closing it, then binding HttpListener is a
    // TOCTOU race -- on a loaded runner another process can take
    // the port in between and Start() throws (or the fixture
    // silently serves someone else's traffic) 13 times per run.
    // Retry on a fresh ephemeral port instead of failing the phase.
    static HttpListener StartFixtureServer(out string origin) {
        for(int attempt=0;attempt<8;attempt++) {
            var picker=new TcpListener(IPAddress.Loopback,0); picker.Start();
            int port=((IPEndPoint)picker.LocalEndpoint).Port; picker.Stop();
            var server=new HttpListener();
            origin="http://127.0.0.1:"+port;
            server.Prefixes.Add(origin+"/");
            try { server.Start(); return server; }
            catch(HttpListenerException) { try{server.Close();}catch{} if(attempt==7) throw; }
        }
        origin=null; return null;
    }
    static void FixtureServerError(HttpListenerContext context,Exception ex) {
        // A fixture assertion must fail fast with its real message, not
        // leave the client hanging until its timeout cancels the request.
        // Synchronous on purpose: the harness is compiled by the .NET
        // Framework csc.exe (C# 5), where await inside a catch block is
        // CS1985; callers invoke this from catch and must not await.
        try {
            if(context==null) return;
            byte[] b=Encoding.UTF8.GetBytes("fixture server assertion: "+ex.Message);
            context.Response.StatusCode=500; context.Response.ContentLength64=b.Length;
            context.Response.OutputStream.Write(b,0,b.Length); context.Response.Close();
        } catch { }
    }
    static void TransportRegression() {
        // Actual HTTP transport against a loopback fixture: no provider account or secret.
        foreach(bool anthropic in new[]{false,true}) foreach(int responseMode in new[]{0,1,2}) {
            bool streaming=responseMode != 0;
            bool serverStreams=responseMode == 1;
            string origin; var fixtureServer=StartFixtureServer(out origin);
            using(var server=fixtureServer) using(var timeout=new CancellationTokenSource(30000)) {
                var serving=Task.Run(async ()=> {
                    HttpListenerContext context=null;
                    try {
                    context=await server.GetContextAsync();
                    Check(context.Request.Url.AbsolutePath==(anthropic?"/v1/messages":"/v1/chat/completions"),"Wrong chat route");
                    Check(anthropic ? context.Request.Headers["x-api-key"]=="fixture-key" && context.Request.Headers["anthropic-version"]=="2023-06-01" : context.Request.Headers["Authorization"]=="Bearer fixture-key","Wrong provider auth headers");
                    using(var reader=new StreamReader(context.Request.InputStream)) {
                        string body=await reader.ReadToEndAsync(); Check(body.Contains("fixture-model") && body.Contains("Reply with OK."),"Diagnostic lost model or text");
                    }
                    string reply=serverStreams
                        ? (anthropic ? "data: {\"type\":\"content_block_delta\",\"delta\":{\"type\":\"text_delta\",\"text\":\"OK\"}}\n\ndata: {\"type\":\"message_stop\"}\n\n" : "data: {\"choices\":[{\"delta\":{\"content\":\"OK\"}}]}\n\ndata: [DONE]\n\n")
                        : (anthropic ? "{\"content\":[{\"type\":\"text\",\"text\":\"OK\"}]}" : "{\"choices\":[{\"message\":{\"content\":\"OK\"}}]}");
                    byte[] bytes=Encoding.UTF8.GetBytes(reply); context.Response.ContentType=serverStreams?"text/event-stream":"application/json";
                    context.Response.ContentLength64=bytes.Length; await context.Response.OutputStream.WriteAsync(bytes,0,bytes.Length); context.Response.Close();
                    } catch(Exception ex) { FixtureServerError(context,ex); throw; }
                });
                Console.WriteLine("TransportRegression plain anthropic="+anthropic+" mode="+responseMode);
                var client=new CustomOpenAiCompatibleAdapter();
                string priorApiType=SettingsManager.Instance.Settings.EndpointConfig("custom").ApiType;
                SettingsManager.Instance.Settings.EndpointConfig("custom").ApiType=anthropic?"OpenAI":"Anthropic";
                client.Configure(new ProviderCredentials {BaseUrl=origin+"/v1",ApiKey="fixture-key",Model="fixture-model",ApiType=anthropic?"Anthropic":"OpenAI"});
                var text=new StringBuilder(); Action<string> delta=streaming ? new Action<string>(x=>text.Append(x)) : null;
                var answer=WaitPumped(client.SendAsync(new ChatRequest{UserTurn=new ChatTurn{Role=ChatRole.User,Text="Reply with OK."}},delta,timeout.Token),35000,"transport send");
                WaitPumpedTask(serving,10000,"transport fixture server");
                Check(answer.Text=="OK" && (!streaming || text.ToString()=="OK"),"Protocol response parsing failed");
                // Restore: leaving the inverted ApiType in settings
                // leaked into every later phase (and the persisted
                // settings file) -- the last iteration left
                // "OpenAI" regardless of the original value.
                SettingsManager.Instance.Settings.EndpointConfig("custom").ApiType=priorApiType;
            }
        }

        // Native tool transport contract: real tools/functionDeclarations must cross the provider
        // boundary and come back as structured ProviderToolCall objects, never only prompt text.
        foreach(bool anthropic in new[]{false,true}) foreach(int responseMode in new[]{0,1,2}) {
            bool streaming=responseMode != 0;
            bool serverStreams=responseMode == 1;
            string origin; var fixtureServer=StartFixtureServer(out origin);
            using(var server=fixtureServer) using(var timeout=new CancellationTokenSource(30000)) {
                var serving=Task.Run(async ()=> {
                    HttpListenerContext context=null;
                    try {
                    context=await server.GetContextAsync();
                    using(var reader=new StreamReader(context.Request.InputStream)) {
                        string body=await reader.ReadToEndAsync();
                        Check(body.Contains("\"tools\"") && body.Contains("\"name\":\"write_to_cell\"") && body.Contains("\"name\":\"list_omnix_tools\"") && !body.Contains("\"name\":\"omnix_tool\"") && !body.Contains("```omnix_tool"),"Native per-tool schema missing from provider request");
                    }

                    string reply;
                    if(!serverStreams && !anthropic)
                        reply="{\"choices\":[{\"message\":{\"content\":null,\"tool_calls\":[{\"id\":\"call1\",\"type\":\"function\",\"function\":{\"name\":\"write_to_cell\",\"arguments\":\"{\\\"sheet\\\":\\\"Sheet1\\\",\\\"address\\\":\\\"B2\\\",\\\"value\\\":42}\"}}]}}]}";
                    else if(serverStreams && !anthropic)
                        reply="data: {\"choices\":[{\"delta\":{\"tool_calls\":[{\"index\":0,\"id\":\"call1\",\"function\":{\"name\":\"write_to_cell\",\"arguments\":\"{\\\"sheet\\\":\\\"Sheet1\\\",\\\"address\\\":\\\"B2\\\",\\\"value\\\":42}\"}}]}}]}\n\ndata: [DONE]\n\n";
                    else if(!serverStreams)
                        reply="{\"content\":[{\"type\":\"tool_use\",\"id\":\"tool1\",\"name\":\"write_to_cell\",\"input\":{\"sheet\":\"Sheet1\",\"address\":\"B2\",\"value\":42}}]}";
                    else
                        reply="data: {\"type\":\"content_block_start\",\"index\":0,\"content_block\":{\"type\":\"tool_use\",\"id\":\"tool1\",\"name\":\"write_to_cell\",\"input\":{}}}\n\ndata: {\"type\":\"content_block_delta\",\"index\":0,\"delta\":{\"type\":\"input_json_delta\",\"partial_json\":\"{\\\"sheet\\\":\\\"Sheet1\\\",\\\"address\\\":\\\"B2\\\",\\\"value\\\":42}\"}}\n\ndata: {\"type\":\"message_stop\"}\n\n";

                    byte[] bytes=Encoding.UTF8.GetBytes(reply);
                    context.Response.ContentType=serverStreams?"text/event-stream":"application/json";
                    context.Response.ContentLength64=bytes.Length;
                    await context.Response.OutputStream.WriteAsync(bytes,0,bytes.Length);
                    context.Response.Close();
                    } catch(Exception ex) { FixtureServerError(context,ex); throw; }
                });

                Console.WriteLine("TransportRegression native anthropic="+anthropic+" mode="+responseMode);
                var client=new OpenAiCompatibleClient(origin+"/v1","Fixture",null,anthropic);
                Action<string> delta=streaming ? new Action<string>(x=>{}) : null;
                var answer=WaitPumped(client.SendAsync(
                    new ChatRequest{UseNativeTools=true,UserTurn=new ChatTurn{Role=ChatRole.User,Text="Create it."}},
                    "fixture-key","fixture-model",delta,timeout.Token),35000,"native transport send");
                WaitPumpedTask(serving,10000,"native transport fixture server");
                Check(answer.HasToolCalls && answer.ToolCalls.Count==1,"Native provider tool call was not materialized");
                Check(answer.ToolCalls[0].Name=="write_to_cell" && answer.ToolCalls[0].ArgumentsJson.Contains("\"value\":42"),"Native tool call decoded incorrectly");
            }
        }
    }
    sealed class SlowProvider : IProviderAdapter {
        public int TransportThread;
        public ProviderInfo Info { get { return new ProviderInfo {Id="custom",Kind=ProviderKind.Cloud,DisplayName="Slow fixture"}; } }
        public void Configure(ProviderCredentials c) {}
        public bool SupportsVisionNow() { return false; }
        public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct) { return Task.FromResult<IReadOnlyList<string>>(new string[0]); }
        public Task<bool> TestConnectionAsync(CancellationToken ct) { return Task.FromResult(true); }
        public Task<ChatResponse> SendAsync(ChatRequest request,Action<string> delta,CancellationToken ct) {
            TransportThread=Thread.CurrentThread.ManagedThreadId;
            Thread.Sleep(250); // Deliberately synchronous provider setup must not freeze Office.
            for(int i=0;i<2000;i++) if(delta!=null) delta("x");
            return Task.FromResult(new ChatResponse {Text="Done"});
        }
    }
    sealed class UncooperativeProvider : IProviderAdapter {
        public int Calls;
        public Action<string> LateDelta;
        public readonly TaskCompletionSource<ChatResponse> Pending=new TaskCompletionSource<ChatResponse>();
        public ProviderInfo Info {get {return new ProviderInfo {Id="custom",Kind=ProviderKind.Cloud,DisplayName="Cancellation fixture"};}}
        public void Configure(ProviderCredentials c) {} public bool SupportsVisionNow(){return false;}
        public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct){return Task.FromResult<IReadOnlyList<string>>(new string[0]);}
        public Task<bool> TestConnectionAsync(CancellationToken ct){return Task.FromResult(true);}
        public Task<ChatResponse> SendAsync(ChatRequest request,Action<string> delta,CancellationToken ct) {
            LateDelta=delta;
            if(Interlocked.Increment(ref Calls)>1) return Task.FromResult(new ChatResponse {Text="Fresh answer"});
            return Pending.Task; // Deliberately ignores ct, modelling a stuck adapter/socket.
        }
    }
    static void UncooperativeCancellationRegression() {
        var settings=SettingsManager.Instance.Settings;
        string old=settings.SelectedProviderId;var privacy=settings.Privacy;bool local=settings.PreferLocalWhenAvailable;
        try {
            settings.SelectedProviderId="custom"; settings.Models["custom"]="fixture-model";settings.Privacy=PrivacyMode.CloudAllowed;settings.PreferLocalWhenAvailable=false;
            var registry=new ProviderRegistry();var provider=new UncooperativeProvider();
            var list=(List<IProviderAdapter>)typeof(ProviderRegistry).GetField("_providers",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(registry);
            list.Clear();list.Add(provider);
            var gateway=new OMNIX.Core.AiGateway.AiGateway(registry);var host=new FakeHost {AllowWrites=true};int deltas=0;
            using(var cancel=new CancellationTokenSource()) {
                var request=gateway.ChatAsync(new ChatRequest {UserTurn=new ChatTurn {Role=ChatRole.User,Text="Create a table"}},host,part=>Interlocked.Increment(ref deltas),new ToolExecutor(),cancel.Token);
                var clock=Stopwatch.StartNew();
                // 30s: cold gateway prologue exceeded 5s, then 10s, on
                // loaded runners (see ResponsiveGatewayRegression).
                while(Volatile.Read(ref provider.Calls)==0 && clock.ElapsedMilliseconds<30000) PumpBriefly();
                Check(provider.Calls==1,"Cancellation fixture did not reach the provider");
                cancel.Cancel(); clock.Restart();
                while(!request.IsCompleted && clock.ElapsedMilliseconds<10000) PumpBriefly();
                Check(request.IsCompleted,"Stop still waits for a provider that ignores cancellation");
                bool cancelled=false;try{WaitPumped(request,10000,"cancelled gateway request");}catch(OperationCanceledException){cancelled=true;}
                Check(cancelled && !provider.Pending.Task.IsCompleted,"Cancellation waited for or consumed an abandoned provider response");
                provider.LateDelta("Late answer from the old request");
                provider.Pending.TrySetResult(new ChatResponse {ToolCalls=new List<ProviderToolCall>{new ProviderToolCall {Name=ToolNames.WriteToCell,ArgumentsJson="{\"address\":\"A1\",\"value\":42}"}}});
                var fresh=WaitPumped(gateway.ChatAsync(new ChatRequest {UserTurn=new ChatTurn {Role=ChatRole.User,Text="Hello"}},host,part=>{},new ToolExecutor(),CancellationToken.None),60000,"gateway round");
                Check(fresh.Text=="Fresh answer" && host.Writes==0 && deltas==0,"Abandoned response reached the document or a new request");
            }
            // Exercise the same wait primitive used by the 120-second gateway deadline quickly.
            var stalled=new TaskCompletionSource<int>();
            using(var deadline=new CancellationTokenSource(40)) {
                bool expired=false;try{WaitPumped(RetryPolicy.WaitWithCancellationAsync(stalled.Task,deadline.Token),5000,"wait deadline");}catch(OperationCanceledException){expired=true;}
                Check(expired && !stalled.Task.IsCompleted,"A non-cooperative task defeated the wait deadline");
                stalled.TrySetException(new InvalidOperationException("Late fixture fault"));
            }
        } finally {settings.SelectedProviderId=old;settings.Privacy=privacy;settings.PreferLocalWhenAvailable=local;}
    }
    static void ResponsiveGatewayRegression() {
        var settings=SettingsManager.Instance.Settings;
        string old=settings.SelectedProviderId; var privacy=settings.Privacy;
        settings.SelectedProviderId="custom"; settings.Models["custom"]="fixture-model"; settings.Privacy=PrivacyMode.CloudAllowed;
        int owner=Thread.CurrentThread.ManagedThreadId, ticks=0;
        var heartbeat=new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(10) };
        heartbeat.Tick+=(sender,args)=>ticks++; heartbeat.Start();
        try {
            var registry=new ProviderRegistry(); var provider=new SlowProvider();
            var list=(List<IProviderAdapter>)typeof(ProviderRegistry).GetField("_providers",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(registry);
            list.Clear(); list.Add(provider);
            var gateway=new OMNIX.Core.AiGateway.AiGateway(registry);
            var runner=typeof(WorkspaceController).Assembly.GetType("OMNIX.Core.Ui.OfficeUi").GetMethod("RunAsync",BindingFlags.Public|BindingFlags.Static,null,new[]{typeof(Dispatcher),typeof(Func<Task>)},null);
            Func<Task> work=async ()=> {
                await gateway.ChatAsync(new ChatRequest {UserTurn=new ChatTurn {Role=ChatRole.User,Text="Hello"}},new FakeHost(),part=>{},new ToolExecutor(),CancellationToken.None);
                Check(Thread.CurrentThread.ManagedThreadId==owner,"Gateway continuation left Office STA");
            };
            var task=(Task)runner.Invoke(null,new object[]{Dispatcher.CurrentDispatcher,work});
            // 30s inner bound (phase budget is 90s): the gateway
            // prologue (skill auto-load, context, journal) runs
            // synchronously on the STA before the provider round,
            // and on a loaded runner that cold path alone exceeded
            // the old 5s deadline -- the task then completed, but
            // the deadline check fired first. Responsiveness is
            // still proven by ticks>=2 + transport off the STA.
            var deadline=Stopwatch.StartNew();
            while(!task.IsCompleted && deadline.ElapsedMilliseconds<30000) {
                PumpBriefly();
            }
            Check(task.IsCompleted,"Responsive gateway timed out"); WaitPumpedTask(task,10000,"responsive gateway");
            Check(ticks>=2 && provider.TransportThread!=owner,"Provider work blocked Office heartbeat");
        } finally {heartbeat.Stop(); settings.SelectedProviderId=old; settings.Privacy=privacy;}
    }
    static void CatalogRoutesRegression() {
        string origin; var fixtureServer=StartFixtureServer(out origin);
        using(var server=fixtureServer) using(var timeout=new CancellationTokenSource(30000)) {
            var serving=Task.Run(async ()=> {
                var context=await server.GetContextAsync();
                Check(context.Request.Url.AbsolutePath=="/accounts/test/ai/models/search","Cloudflare discovery used wrong route");
                Check(context.Request.QueryString["format"]=="openrouter" && context.Request.QueryString["page"]=="1","Cloudflare query missing");
                Check(context.Request.Headers["Authorization"]=="Bearer fixture-key","Catalog auth missing");
                byte[] bytes=Encoding.UTF8.GetBytes("{\"data\":[{\"id\":\"@cf/test\"}]}");
                context.Response.ContentType="application/json"; context.Response.ContentLength64=bytes.Length;
                await context.Response.OutputStream.WriteAsync(bytes,0,bytes.Length); context.Response.Close();
            });
            var client=new OpenAiCompatibleClient(origin+"/accounts/test/ai/v1","Cloudflare fixture",catalogPath:"../models/search?format=openrouter&per_page=100",pagedCatalog:true);
            var models=WaitPumped(client.ListModelsAsync("fixture-key",timeout.Token),35000,"catalog list");
            WaitPumpedTask(serving,10000,"catalog fixture server"); Check(models.Count==1 && models[0]=="@cf/test","Cloudflare catalog decode failed");
        }
    }
    static void AsyncContextRegression() {
        SynchronizationContext.SetSynchronizationContext(null);
        int owner=Thread.CurrentThread.ManagedThreadId;
        var bubble=new ChatBubble(new ChatTurn {Role=ChatRole.Assistant,Text="test"});
        var runner=typeof(WorkspaceController).Assembly.GetType("OMNIX.Core.Ui.OfficeUi").GetMethod("RunAsync",BindingFlags.Public|BindingFlags.Static,null,new[]{typeof(Dispatcher),typeof(Func<Task>)},null);
        foreach(bool fail in new[]{false,true}) {
            bool caught=false,finalized=false;
            Func<Task> work=async ()=> {
                try {
                    await Task.Delay(25);
                    Check(Thread.CurrentThread.ManagedThreadId==owner,"Async continuation left Office dispatcher");
                    bubble.ReplaceText("پاسخ **خوانا**");
                    if(fail) throw new InvalidOperationException("synthetic failure");
                } catch(InvalidOperationException) { caught=true; bubble.ReplaceText("Handled"); }
                finally { Check(Thread.CurrentThread.ManagedThreadId==owner,"Finally left Office dispatcher"); finalized=true; }
            };
            var task=(Task)runner.Invoke(null,new object[]{Dispatcher.CurrentDispatcher,work});
            var timer=Stopwatch.StartNew();
            while(!task.IsCompleted && timer.ElapsedMilliseconds<30000) {
                PumpBriefly();
            }
            Check(task.IsCompleted,"Dispatcher async test timed out"); WaitPumpedTask(task,10000,"dispatcher async");
            Check(finalized && caught==fail,"Async error recovery failed");
        }
        Check(CustomOpenAiCompatibleAdapter.NormalizeBaseUrl("https://example.org")=="https://example.org/v1","Root URL routing failed");
        Check(CustomOpenAiCompatibleAdapter.NormalizeBaseUrl("https://example.org/proxy/v1/messages")=="https://example.org/proxy/v1","Anthropic path normalization failed");
        Check(CustomOpenAiCompatibleAdapter.NormalizeBaseUrl("https://example.org",CustomApiMode.Gemini)=="https://example.org/v1beta","Gemini root normalization failed");
        Check(CustomOpenAiCompatibleAdapter.NormalizeBaseUrl("https://example.org/v1/chat/completions",CustomApiMode.Anthropic)=="https://example.org/v1/chat/completions","Wrong-mode suffix must not be stripped");
        var anthropic=new OpenAiCompatibleClient("https://example.org/v1","Fixture",null,true);
        anthropic.SetModel("fixture-model");
        string payload=anthropic.BuildPayload(new ChatRequest{SystemPrompt="Office context",UserTurn=new ChatTurn{Role=ChatRole.User,Text="Hello"}},false);
        // Exact pin, not a range: Anthropic requires max_tokens and a
        // top-level system field (never a system-role message). The
        // default cap is 16384 (ProviderProtocol.AnthropicDefaultMaxTokens;
        // the old 4096 truncated long database/tool answers) -- changing
        // that default must update this pin and AdapterContractTests
        // together, never silently drift from the builder again.
        Check(payload.Contains("\"max_tokens\":16384") && payload.Contains("\"system\":\"Office context\"") && payload.Contains("\"messages\":[{\"role\":\"user\",\"content\":\"Hello\"}]") && !payload.Contains("\"role\":\"system\""),"Anthropic payload format invalid");
        string nativeAnthropic=anthropic.BuildPayload(new ChatRequest{UseNativeTools=true,SystemPrompt="Office context",UserTurn=new ChatTurn{Role=ChatRole.User,Text="Create"}},false);
        Check(nativeAnthropic.Contains("\"tools\"") && nativeAnthropic.Contains("\"name\":\"write_to_cell\"") && nativeAnthropic.Contains("\"name\":\"list_omnix_tools\"") && !nativeAnthropic.Contains("\"name\":\"omnix_tool\"") && !nativeAnthropic.Contains("```omnix_tool"),"Anthropic native per-tool schema missing");
        var gemini=new GeminiAdapter();
        string geminiPayload=gemini.BuildPayload(new ChatRequest{UseNativeTools=true,UserTurn=new ChatTurn{Role=ChatRole.User,Text="Create"}},false);
        Check(geminiPayload.Contains("functionDeclarations") && geminiPayload.Contains("write_to_cell") && geminiPayload.Contains("list_omnix_tools") && !geminiPayload.Contains("args_json") && !geminiPayload.Contains("\"name\":\"omnix_tool\""),"Gemini typed function declarations missing");
        var ollama=new OllamaAdapter();
        string ollamaPayload=ollama.BuildPayload(new ChatRequest{UseNativeTools=true,UserTurn=new ChatTurn{Role=ChatRole.User,Text="Create"}});
        Check(ollamaPayload.Contains("\"tools\"") && ollamaPayload.Contains("\"name\":\"write_to_cell\"") && ollamaPayload.Contains("\"name\":\"list_omnix_tools\"") && !ollamaPayload.Contains("\"name\":\"omnix_tool\"") && !ollamaPayload.Contains("```omnix_tool"),"Ollama native per-tool schema missing");
    }
    [STAThread] static int Main() {
        try {
          // Prelude phased too: cold localization, tool-call parsing and
          // reference lookups used to run before the first Phase, so a
          // hang there was anonymous until the outer 910s kill.
          PhaseBounded("Prelude",90000,()=>{
            // Cold lookup on a background thread before there is a WPF Application or view.
            Exception backgroundError = null;
            var thread = new Thread(() => {
                try { Check(Strings.T("S.Tab.Chat") == "Chat", "Cold background localization failed"); }
                catch (Exception ex) { backgroundError = ex; }
            });
            thread.SetApartmentState(ApartmentState.MTA); thread.Start();
            Check(thread.Join(30000), "Cold localization timed out");
            if (backgroundError != null) throw backgroundError;
            Check(Application.Current == null, "Test must model Office without a WPF Application");
            var xmlCall = OMNIX.Core.Tools.ToolCallParser.Parse("Checking...<tool_call>omnix_tool\n{\"tool\":\"read_document_section\",\"args\":{\"sheet\":\"test\"}}</tool_call>");
            Check(xmlCall != null && xmlCall.Name == "read_document_section", "XML tool call not parsed");
            Check(OMNIX.Core.Tools.ToolCallParser.Parse("```omnix_tool {\"tool\":\"read_selection\"}```").Name == "read_selection", "Inline fenced call not parsed");
            var nativeCall = OMNIX.Core.Tools.ToolCallParser.Parse("<|tool_call_start|>[write_to_cell(sheet='Sheet1', address='B2', value='کد محصول')]<|tool_call_end|>");
            Check(nativeCall != null && nativeCall.Name == "write_to_cell" && nativeCall.ArgumentsJson.Contains("کد محصول"), "Provider-native tool call not parsed");
            var nativeTable = OMNIX.Core.Tools.ToolCallParser.Parse("<|tool_call_start|>[create_data_table(sheet='محصولات', uniqueName=True, headers=['کد','وزن'], rows=[['T001',3]])]<|tool_call_end|>");
            Check(nativeTable != null && nativeTable.Name == "create_data_table" && nativeTable.ArgumentsJson.Contains("\"uniqueName\":true"), "Nested native table arguments not parsed");
            var namespacedFallback = OMNIX.Core.Tools.ToolCallParser.Parse("[omnix.write_to_cell(sheet='Sheet1', address='A1', value='x')]");
            Check(namespacedFallback != null && namespacedFallback.Name == "write_to_cell", "Namespaced text-fallback tool name was not normalized before whitelist");
            Check(OMNIX.Core.Tools.ToolCallParser.Parse("<tool_call>broken").Name == "", "Incomplete call must fail closed");
            Check(OMNIX.Core.Tools.ToolCallParser.Parse("plain answer") == null, "Plain answer treated as a tool");
            Check(OMNIX.Core.Tools.ToolCallParser.Parse("<tool_call>{\"tool\":\"read_selection\"}</tool_call><tool_call>{}</tool_call>").Name == "read_selection", "First valid parallel call not accepted");
            var filterType = typeof(OMNIX.Core.Tools.ToolCallParser).Assembly.GetType("OMNIX.Core.AiGateway.ToolProtocolDeltaFilter", true);
            foreach (string protocol in new[] { "<tool_call>omnix_tool\n{}\n</tool_call>", "```omnix_tool\n{}\n```", "<|tool_call_start|>[read_selection()]<|tool_call_end|>" })
            {
                var visible = new System.Text.StringBuilder();
                var filter = Activator.CreateInstance(filterType, new object[] { new Action<string>(part => visible.Append(part)) });
                foreach (char ch in "Visible prefix " + protocol)
                    filterType.GetMethod("OnDelta").Invoke(filter, new object[] { ch.ToString() });
                filterType.GetMethod("Complete").Invoke(filter, new object[] { false, protocol });
                Check(visible.ToString() == "Visible prefix ", "Split tool protocol leaked into chat");
            }
            Console.WriteLine("PHASE Prelude parsers-done"); Console.Out.Flush();
            Check(OMNIX.Core.Reference.OfficeReference.Search("Excel", "DSUM").Contains("functions/dsum-function"), "Reference catalog missing DSUM");
            Console.WriteLine("PHASE Prelude reference-dsum-done"); Console.Out.Flush();
            string faReference = OMNIX.Core.Reference.OfficeReference.Search("Excel", "SUM", 0, "fa");
            string enReference = OMNIX.Core.Reference.OfficeReference.Search("Excel", "SUM", 0, "en");
            Check(!string.IsNullOrWhiteSpace(faReference) && faReference != enReference && faReference.Contains("Excel") && faReference.Contains("Microsoft"), "Persian reference mode missing");
            Check(OmnixSettings.CreateDefaults().Privacy==PrivacyMode.CloudAllowed,"Fresh install cloud default incorrect");
            Check(OmnixSettings.CreateDefaults().Theme==ThemeMode.Dark,"Fresh install theme is not black/Dark");
            Check(OmnixSettings.CreateDefaults().SchemaVersion==6,"Fresh install schema is not 6");
            Check(typeof(OMNIX.Core.Ui.Dialogs.OmnixDialogs).GetMethod("ConfirmFailover")==null,"Switch-provider dialog returned");
            Check(typeof(AiGateway).GetEvent("SuggestFailover")==null,"Switch-provider event returned");
            Check(typeof(AiGateway).Assembly.GetType("OMNIX.Core.AiGateway.FailoverPolicy")==null,"FailoverPolicy returned");
            Console.WriteLine("PHASE Prelude reference-sum-done"); Console.Out.Flush();
            Check(DeterministicFallback.ShouldBuildFirst("سلام میشه برم یک بار یک دیتابیس دوکان بسازی",null),"Deterministic shop build not eligible");
            Check(!DeterministicFallback.ShouldBuildFirst("برای دکانم دیتابیس بساز با ستون‌های خاص و فیلدهای من",null),"Custom request must go to the model");
            var titled=ExcelTableBuilder.ValidatePlan("{\"sheet\":\"Gold\",\"title\":\"Shop\",\"headers\":[\"Weight\",\"Total\"],\"rows\":[[5,{\"formula\":\"=A5*2\"}]]}");
            Check(ExcelTableBuilder.HeaderRow(titled)==4,"Separate heading did not reserve rows above table");
            try { ExcelTableBuilder.ValidatePlan("{\"sheet\":\"Gold\",\"title\":\"Shop\",\"startRow\":1,\"headers\":[\"A\"],\"rows\":[]}"); throw new Exception("Overlapping heading accepted"); } catch(ArgumentException) {}
            try { ExcelTableBuilder.ValidatePlan("{\"sheet\":\"Gold\",\"headers\":[\"A\"],\"rows\":[[\"=A2*2\"]]}"); throw new Exception("Unevaluated formula string accepted"); } catch(ArgumentException) {}
            Check(OfficeCapabilityRegistry.Exists(HostType.Excel,"sheet.heading"),"Native heading capability unavailable");
          });
            // Gateway fixture phases select provider "custom" with a
            // fixture adapter, but credentials are built from real
            // settings: without a stored key the gateway refuses
            // ("API key is required") before the fixture transport
            // ever runs. Give the fixture a dummy key through the
            // proper settings path (never a real key, no network:
            // every phase replaces the registry with its fixture),
            // pin Plan mode + no local preference for determinism,
            // and restore everything after the gateway block so the
            // Settings UI phases see the original state.
            string fixtureOldKey=SettingsManager.Instance.GetApiKey("custom");
            var fixtureOldMode=SettingsManager.Instance.Settings.AgentMode;
            bool fixtureOldLocal=SettingsManager.Instance.Settings.PreferLocalWhenAvailable;
            string fixtureOldProvider=SettingsManager.Instance.Settings.SelectedProviderId;
            var fixtureOldPrivacy=SettingsManager.Instance.Settings.Privacy;
            string fixtureOldModel; bool fixtureHadModel=SettingsManager.Instance.Settings.Models.TryGetValue("custom",out fixtureOldModel);
            string fixtureOldApiType=SettingsManager.Instance.Settings.EndpointConfig("custom").ApiType;
            SettingsManager.Instance.SetApiKey("custom","fixture-key");
            SettingsManager.Instance.Settings.AgentMode=AgentMode.Plan;
            SettingsManager.Instance.Settings.PreferLocalWhenAvailable=false;
            try {
            PhaseBounded("TransportRegression",180000,TransportRegression);
            PhaseBounded("AsyncContextRegression",90000,AsyncContextRegression);
            PhaseBounded("ResponsiveGatewayRegression",90000,ResponsiveGatewayRegression);
            PhaseBounded("UncooperativeCancellationRegression",90000,UncooperativeCancellationRegression);
            PhaseBounded("CatalogRoutesRegression",90000,CatalogRoutesRegression);
            PhaseBounded("ExecutionPlanRegression",90000,ExecutionPlanRegression);
            PhaseBounded("TaskLifecycleRegression",90000,TaskLifecycleRegression);
            PhaseBounded("ScopeIdentityRegression",90000,ScopeIdentityRegression);
            PhaseBounded("NativeContractGatewayRegression",150000,NativeContractGatewayRegression);
            PhaseBounded("PlanRecoveryGatewayRegression",90000,PlanRecoveryGatewayRegression);
            PhaseBounded("SegmentGatewayRegression",510000,SegmentGatewayRegression);
            PhaseBounded("ModelEvidenceRegression",150000,ModelEvidenceRegression);
            PhaseBounded("OperationProgressRegression",90000,OperationProgressRegression);
            PhaseBounded("CapabilityRegression",90000,CapabilityRegression);
            PhaseBounded("AccessRecoveryRegression",150000,AccessRecoveryRegression);
            PhaseBounded("NativeGatewayRegression",90000,NativeGatewayRegression);
            PhaseBounded("VerificationEnforcementRegression",90000,VerificationEnforcementRegression);
            } finally {
                // Restore in finally, not after the block: a phase
                // failure used to skip the restore and leave the
                // fixture key/mode persisted in the runner settings
                // file for every later acceptance step. Phases set
                // Models["custom"]="fixture-model" and never restore
                // it, so the model/ApiType/provider/privacy snapshot
                // is restored here too -- Settings UI phases must
                // see the original state, not fixture leftovers.
                SettingsManager.Instance.SetApiKey("custom",fixtureOldKey);
                SettingsManager.Instance.Settings.AgentMode=fixtureOldMode;
                SettingsManager.Instance.Settings.PreferLocalWhenAvailable=fixtureOldLocal;
                SettingsManager.Instance.Settings.SelectedProviderId=fixtureOldProvider;
                SettingsManager.Instance.Settings.Privacy=fixtureOldPrivacy;
                if(fixtureHadModel) SettingsManager.Instance.Settings.Models["custom"]=fixtureOldModel;
                else SettingsManager.Instance.Settings.Models.Remove("custom");
                SettingsManager.Instance.Settings.EndpointConfig("custom").ApiType=fixtureOldApiType;
            }
            // Tail: every step phased + watchdog-bounded. This tail used to
            // run un-phased after VerificationEnforcementRegression, so a
            // hang here (first compiled-WPF construction, ElementHost,
            // lazy Settings/About navigation, dropdown popups, snapshots)
            // was anonymous until the outer 910s kill.
            PhaseBounded("CredentialConstruction",30000,()=>{
                var watch = Stopwatch.StartNew();
                var router = new ProviderRouter(new ProviderRegistry());
                router.BuildCredentials("ollama"); router.BuildCredentials("lmstudio");
                Console.WriteLine("CredentialConstruction elapsed "+watch.ElapsedMilliseconds+"ms"); Console.Out.Flush();
                Check(watch.ElapsedMilliseconds < 5000, "Credential construction blocks on discovery: "+watch.ElapsedMilliseconds+"ms");
            });
            for (int i = 0; i < 3; i++) {
                int cycle=i;
                WorkspaceView view=null;
                TaskPaneHostControl host=null;
                PhaseBounded("WpfCycle"+cycle+"Construct",90000,()=>{
                    view = new WorkspaceView(null); // Loads actual compiled BAML, including Checked events.
                    view.Resources.MergedDictionaries.Add(Strings.Dictionary);
                    ThemeManager.Instance.ApplyTo(view);
                    host = new TaskPaneHostControl(view);
                    host.Width = 360; host.Height = 640;
                });
                try {
                    PhaseBounded("WpfCycle"+cycle+"HostLayout",90000,()=>{
                        host.CreateControl();
                        view.Measure(new Size(360, 640)); view.Arrange(new Rect(0, 0, 360, 640)); view.UpdateLayout();
                    });
                    PhaseBounded("WpfCycle"+cycle+"Navigation",90000,()=>{
                        var chat = (FrameworkElement)view.FindName("ChatPage");
                        var settings = (FrameworkElement)view.FindName("SettingsPage");
                        var about = (FrameworkElement)view.FindName("AboutPage");
                        Check(chat.Visibility == Visibility.Visible && settings.Visibility == Visibility.Collapsed, "Initial chat visibility wrong");
                        view.ShowSettingsTab();
                        Check(settings.Visibility == Visibility.Visible && chat.Visibility == Visibility.Collapsed, "Settings navigation failed");
                        ((RadioButton)view.FindName("TabAbout")).IsChecked = true;
                        Check(about.Visibility == Visibility.Visible && settings.Visibility == Visibility.Collapsed, "About navigation failed");
                        Check(view.About!=null && view.About.FindName("DiagnosticsButton")!=null,"Diagnostic export control missing");
                        ((RadioButton)view.FindName("TabChat")).IsChecked = true;
                        Check(chat.Visibility == Visibility.Visible && about.Visibility == Visibility.Collapsed, "Chat navigation failed");
                        Check(view.FindResource("S.Tab.Chat") as string == "Chat", "UI localization failed after background lookup");
                        // Drain queued lazy-page work (About system-card /
                        // learning continuations) incrementally instead of
                        // letting it pile up behind the cycle-end pump.
                        PumpDispatcher(10000,"navigation drain");
                    });
                    if(cycle==0) {
                        PhaseBounded("SettingsRegression",90000,()=>SettingsRegression(view));
                        PhaseBounded("CompactChatRegression",90000,()=>CompactChatRegression(view));
                    }
                    PhaseBounded("WpfCycle"+cycle+"Pump",30000,()=>PumpDispatcher(10000,"WPF cycle"));
                } finally {
                    if(host!=null) PhaseBounded("WpfCycle"+cycle+"Dispose",30000,()=>host.Dispose());
                }
            }
            Console.WriteLine("PASS: cold background localization; nonblocking credentials; three compiled WPF/ElementHost construction, navigation and dispatcher cycles.");
            return 0;
        } catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
}
'@
$file = Join-Path $bin 'workspace-startup-test.cs'
$exe = Join-Path $bin 'workspace-startup-test.exe'
$source | Set-Content $file -Encoding UTF8
$refs = @('System.dll','System.Core.dll','System.Xaml.dll','System.Windows.Forms.dll','System.Drawing.dll','System.Net.Http.dll') | ForEach-Object { Join-Path $framework $_ }
$refs += @('WindowsBase.dll','PresentationCore.dll','PresentationFramework.dll','WindowsFormsIntegration.dll') | ForEach-Object { Join-Path $wpf $_ }
$refs += Join-Path $bin 'OMNIX.Core.dll'
$refs += Join-Path $bin 'Newtonsoft.Json.dll'
$cscExe = Join-Path $framework 'csc.exe'
foreach ($ref in @($cscExe) + $refs) {
    if (-not (Test-Path -LiteralPath $ref)) { throw "WPF harness compile input missing: $ref" }
}
$cscArgs = @('/nologo','/langversion:5','/fullpaths','/target:exe',('/out:' + $exe)) + @($refs | ForEach-Object { '/reference:' + $_ }) + @($file)
# Bounded compile with captured output. The previous Start-Process form
# discarded csc stdout/stderr AND read $csc.ExitCode after only a timed
# WaitForExit: under Windows PowerShell 5.1 ExitCode is $null when the
# handle was never cached before exit, and $null -ne 0 threw 'failed to
# compile' anonymously (PR209 c5d45a2) even though the embedded C# is
# clean C# 5 (proven by local Roslyn /langversion:5 compile against
# net48 refs + OMNIX.Core). ProcessStartInfo + async reads + no-arg
# WaitForExit makes the exit code trustworthy and any real csc error
# named in the annotation.
$quotedArgs = @($cscArgs | ForEach-Object { if ($_ -match '[\s"]') { '"' + ($_ -replace '(\\+)"', '$1$1\"') + '"' } else { $_ } })
$cscInfo = New-Object Diagnostics.ProcessStartInfo
$cscInfo.FileName = $cscExe
$cscInfo.Arguments = $quotedArgs -join ' '
$cscInfo.UseShellExecute = $false
$cscInfo.RedirectStandardOutput = $true
$cscInfo.RedirectStandardError = $true
$csc = New-Object Diagnostics.Process
$csc.StartInfo = $cscInfo
[void]$csc.Start()
$cscOutRead = $csc.StandardOutput.ReadToEndAsync()
$cscErrRead = $csc.StandardError.ReadToEndAsync()
if (-not $csc.WaitForExit(120000)) {
    try { $csc.Kill() } catch { }
    throw 'WPF regression harness compile exceeded 120 seconds.'
}
$csc.WaitForExit()
$cscOut = $cscOutRead.Result; $cscErr = $cscErrRead.Result
if ($cscOut) { Write-Host $cscOut }
if ($cscErr) { Write-Host $cscErr }
if ($null -eq $csc.ExitCode) { throw 'WPF harness csc exit code unavailable (process handle lost).' }
if ($csc.ExitCode -ne 0) {
    $detail = (($cscOut + "`n" + $cscErr) -replace '%','%25' -replace "`r",'%0D' -replace "`n",'%0A')
    if ($detail.Length -gt 1500) { $detail = $detail.Substring(0,1500) }
    Write-Host "::error title=WPF harness csc compile (exit $($csc.ExitCode))::$detail"
    throw "WPF regression harness failed to compile (csc exit $($csc.ExitCode))."
}
if (-not (Test-Path -LiteralPath $exe)) { throw 'csc reported success but workspace-startup-test.exe is missing.' }

# Diagnostics must exist on EVERY outcome: previously the acceptance
# json was written only on success and stdout/stderr lived in bin and
# were deleted, so a red build job reported "diagnostics unavailable"
# with no artifact naming the failing phase/exception.
function Write-StartupDiagnostics([string]$outText,[string]$errText,[int]$code) {
    $dir = Join-Path $root 'build\artifact'
    New-Item -ItemType Directory -Force $dir | Out-Null
    ("exitCode=" + $code + "`n--- stdout ---`n" + $outText + "`n--- stderr ---`n" + $errText) |
        Set-Content (Join-Path $dir 'workspace-startup-diagnostics.log') -Encoding UTF8
    $last = @($outText -split "`n" | Where-Object { $_ -match '^PHASE ' }) | Select-Object -Last 1
    @{TestId='WORKSPACE-STARTUP-WPF-001';OverallPass=$false;ExitCode=$code;LastPhase=[string]$last;RealOfficeTested=$false} |
        ConvertTo-Json | Set-Content (Join-Path $dir 'workspace-startup-acceptance.json') -Encoding UTF8
}

$stdout = Join-Path $bin 'workspace-startup-test.stdout'
$stderr = Join-Path $bin 'workspace-startup-test.stderr'
$info = New-Object Diagnostics.ProcessStartInfo
$info.FileName = $exe
# The harness writes snapshots to the relative path build/artifact/*.png;
# pin the working directory so they land in the repo artifact folder (where
# CI uploads settings-*.png) regardless of the caller's current directory.
$info.WorkingDirectory = $root
$info.UseShellExecute = $false
$info.RedirectStandardOutput = $true
$info.RedirectStandardError = $true
$p = New-Object Diagnostics.Process
$p.StartInfo = $info
[void]$p.Start()
$outRead = $p.StandardOutput.ReadToEndAsync()
$errRead = $p.StandardError.ReadToEndAsync()
# 910s bound (segment fixture runs 50 progress-aware rounds, 240s/arm cap; phase markers name any hang): the harness runs ~15 gateway/transport regressions (12 loopback
# HTTP exchanges, segment loops) plus three compiled-WPF construction cycles
# with settings/chat snapshots. A 30s total budget is fragile on a shared
# windows-2022 runner and turns a slow-but-healthy run into a false failure;
# Phase markers (including every WPF tail step) + timer-enforced pumped
# waits + a synchronous-step watchdog fail a genuine hang named and fast,
# inside this outer bound; this kill is only the last resort.
if (-not $p.WaitForExit(910000)) {
    $p.Kill(); $p.WaitForExit()
    $partialOut = $outRead.Result; $partialErr = $errRead.Result
    $partialOut | Set-Content $stdout; $partialErr | Set-Content $stderr
    Write-StartupDiagnostics $partialOut $partialErr -1
    Write-Host $partialOut; Write-Host $partialErr
    $lastPhase = @($partialOut -split "`n" | Where-Object { $_ -match '^PHASE ' }) | Select-Object -Last 1
    Write-Host "::error title=WPF workspace startup regression timeout::exceeded 910 seconds; last phase: $lastPhase"
    throw "WPF startup/dispatcher exceeded 910 seconds. Last phase: $lastPhase"
}
$p.WaitForExit()
$outRead.Result | Set-Content $stdout
$errRead.Result | Set-Content $stderr
Get-Content $stdout | Write-Host
Get-Content $stderr | Write-Host
if ($p.ExitCode -ne 0) {
    # Surface the harness exception as a GitHub annotation: step logs are
    # not always readable (public log download can 403), annotations are.
    Write-StartupDiagnostics $outRead.Result $errRead.Result $p.ExitCode
    # Tail, not head: the exception and last PHASE are at the END of the
    # output; truncating to the first 1500 chars showed only Prelude
    # markers and hid the actual failure (PR226 cdd0cf3 red build).
    $combined = $outRead.Result + "`n" + $errRead.Result
    $lastPhase = @($outRead.Result -split "`n" | Where-Object { $_ -match '^PHASE ' }) | Select-Object -Last 1
    if ($combined.Length -gt 1400) { $combined = $combined.Substring($combined.Length - 1400) }
    $detail = (("lastPhase: " + $lastPhase + "`n" + $combined) -replace '%','%25' -replace "`r",'%0D' -replace "`n",'%0A')
    Write-Host "::error title=WPF workspace startup regression::$detail"
    throw "WPF startup regression failed ($($p.ExitCode))."
}
New-Item -ItemType Directory -Force (Join-Path $root 'build\artifact') | Out-Null
@{TestId='WORKSPACE-STARTUP-WPF-001';OverallPass=$true;Cycles=3;ColdBackgroundLocalization=$true;CredentialConstructionBounded=$true;DarkAndLightDropdownContrastPass=$true;EditableModelBindingPass=$true;OfficePaneDispatcherPass=$true;AsyncContinuationWithoutSynchronizationContextPass=$true;AnthropicPayloadPass=$true;OpenAIAndAnthropicHttpAndStreamingPass=$true;NavigationScopeIsolationPass=$true;TablePlanValidationPass=$true;RealOfficeTested=$false} | ConvertTo-Json | Set-Content (Join-Path $root 'build\artifact\workspace-startup-acceptance.json')

Remove-Item -LiteralPath $file,$exe,$stdout,$stderr -Force
