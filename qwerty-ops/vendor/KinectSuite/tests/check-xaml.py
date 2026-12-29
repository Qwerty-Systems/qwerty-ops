#!/usr/bin/env python3
"""Static consistency check for WPF pages (no Windows needed).

For every Foo.xaml with a Foo.xaml.cs next to it:
  - the XAML is well-formed XML
  - every event handler named in the XAML (Click=, SelectionChanged=, ...) is defined in the code-behind
  - every x:Name referenced as an identifier in the code-behind is declared in the XAML
  - every {StaticResource X} refers to a key defined in Resources/Styles.xaml (or the page itself)
Exit code 1 on any problem.
"""
import re, sys, glob, os
import xml.etree.ElementTree as ET

root = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "KinectSuite")
styles = open(os.path.join(root, "Resources", "Styles.xaml"), encoding="utf-8-sig").read()
style_keys = set(re.findall(r'x:Key="([^"]+)"', styles))

EVENT_ATTRS = re.compile(r'\b(?:Click|Checked|Unchecked|SelectionChanged|TextChanged|KeyDown|KeyUp|LostFocus|GotFocus|Loaded|Unloaded|MouseDown|MouseUp|ValueChanged|Closed|Closing|DropDownClosed|MouseLeftButtonDown|PreviewKeyDown|SizeChanged|Tick)="([A-Za-z_][A-Za-z0-9_]*)"')
NAME_ATTR = re.compile(r'x:Name="([A-Za-z_][A-Za-z0-9_]*)"')

problems = 0
checked = 0
targets = sys.argv[1:] or glob.glob(os.path.join(root, "**", "*.xaml"), recursive=True)
for xaml_path in sorted(targets):
    if os.path.basename(xaml_path) in ("App.xaml", "Styles.xaml"): continue
    cs_path = xaml_path + ".cs"
    if not os.path.exists(cs_path): continue
    checked += 1
    xaml = open(xaml_path, encoding="utf-8-sig").read()
    cs = open(cs_path, encoding="utf-8-sig").read()
    rel = os.path.relpath(xaml_path, root)

    try:
        ET.fromstring(xaml)
    except ET.ParseError as e:
        print(f"{rel}: XML error: {e}"); problems += 1; continue

    names = set(NAME_ATTR.findall(xaml))
    handlers = set(EVENT_ATTRS.findall(xaml))
    for h in sorted(handlers):
        if not re.search(r'\b(?:void|Task|async\s+void|async\s+Task)\s+' + re.escape(h) + r'\s*\(', cs):
            print(f"{rel}: handler '{h}' referenced in XAML but not defined in code-behind"); problems += 1

    # identifiers that look like controls: Foo.Text / Foo.IsChecked / Foo.Items / Foo.Visibility ... used in code but not declared
    used = set(re.findall(r'(?<![\w.])([A-Z][A-Za-z0-9]+)\.(?:Text|IsChecked|Items|ItemsSource|SelectedItem|SelectedIndex|Visibility|Content|IsEnabled|Value|Style|Fill|Clear|AppendText|ScrollToEnd|Focus|IsReadOnly|Foreground|Background|DisplayMemberPath|SelectionChanged)\b', cs))
    declared_in_cs = set(re.findall(r'\b(?:private|public|internal)?\s*(?:readonly\s+)?[A-Z][A-Za-z<>\[\], ]*\s+(_?[A-Z][A-Za-z0-9]+)\s*(?:=|;|\{)', cs))
    known_types = {"AppConfig","Visibility","MessageBox","Clipboard","Process","File","Path","Regex","Math","String","Enum","DateTime","TimeSpan","Task","Dispatcher","AgentService","AgentScheduler","AgentMemory","AgentPaths","ApprovalBroker","VoiceMode","LocalSpeech","ModelRoles","LocalModelCatalog","SystemInfo","OllamaAdmin","AuditLog","AgentProfiles","AgentRunner","AiToolRegistry","KinectAgentHost","KinectManager","IntegrationsHub","Window","Convert","MiniJson","LlmClient","AppConfig","Keys","Environment","CultureInfo","Brushes","Colors","Application","ScheduleParser","Thread","Interlocked","Stopwatch","Core","Assistant","Instance","Engine","System","DispatcherPriority","Slider"}
    for u in sorted(used):
        if u in names or u in declared_in_cs or u in known_types: continue
        # locals declared with var/explicit type and property access (e.g. row.Id) start lowercase, so uppercase hits are controls
        print(f"{rel}: code-behind uses '{u}' but no x:Name=\"{u}\" in the XAML"); problems += 1

    for key in sorted(set(re.findall(r'\{StaticResource ([A-Za-z0-9_]+)\}', xaml))):
        if key not in style_keys and f'x:Key="{key}"' not in xaml:
            print(f"{rel}: StaticResource '{key}' not found in Styles.xaml"); problems += 1

print(f"checked {checked} page(s); {problems} problem(s)")
sys.exit(1 if problems else 0)
