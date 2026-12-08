# Dot-sourced by the launcher. The bundled C# executable reads the index.
$searchEnginePath = Join-Path $RepositoryRoot 'bin\WinTools.Search.exe'
$searchDataPath = Join-Path $env:LOCALAPPDATA 'WinTools\search'
$searchConfigPath = Join-Path $searchDataPath 'SearchSettings.json'
$searchTaskName = 'WinTools-Search-' + [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
$searchViews = @{}
function Get-SearchExecutable {
  if (-not (Test-Path -LiteralPath $searchEnginePath -PathType Leaf)) { throw '検索エンジンがありません。GitHub Releases の配布用 ZIP を使用してください。' }
  return $searchEnginePath
}
function Start-SearchProcess {
  param([string]$Command, [string]$Request, [string]$Output)
  $exe = Get-SearchExecutable
  $arguments = @($Command, '--base', ('"' + $searchDataPath + '"'))
  if ($Request) { $arguments += @('--request', ('"' + $Request + '"')) }
  if ($Output) { $arguments += @('--output', ('"' + $Output + '"')) }
  Start-Process -FilePath $exe -ArgumentList $arguments -WindowStyle Hidden -PassThru -ErrorAction Stop
}
function Get-SearchConfiguration {
  if (Test-Path -LiteralPath $searchConfigPath) {
    return (Get-Content -LiteralPath $searchConfigPath -Raw -Encoding UTF8 | ConvertFrom-Json -ErrorAction Stop)
  }
  return [pscustomobject]@{ schemaVersion=1; fileRoots=@(); grepRoots=@(); allowContentCache=$false; intervalMinutes=60; maxFileMB=50; maxCacheMB=5120; scanDelayMs=2; maxResults=1000; watchChanges=$true }
}
function Save-SearchConfiguration {
  param($Config)
  [void][IO.Directory]::CreateDirectory($searchDataPath)
  $tmp = $searchConfigPath + '.' + [guid]::NewGuid().ToString('N') + '.tmp'
  try {
    [IO.File]::WriteAllText($tmp, ($Config | ConvertTo-Json -Depth 8), [Text.UTF8Encoding]::new($false))
    if ([IO.File]::Exists($searchConfigPath)) { [IO.File]::Replace($tmp,$searchConfigPath,[NullString]::Value) } else { [IO.File]::Move($tmp,$searchConfigPath) }
  } finally { if ([IO.File]::Exists($tmp)) { [IO.File]::Delete($tmp) } }
}
function Register-SearchIndexer {
  $exe = Get-SearchExecutable
  $identity = [Security.Principal.WindowsIdentity]::GetCurrent().Name
  $action = New-ScheduledTaskAction -Execute $exe -Argument ('loop --base "' + $searchDataPath + '"') -WorkingDirectory (Split-Path -Parent $searchEnginePath)
  $trigger = New-ScheduledTaskTrigger -AtLogOn -User $identity
  $principal = New-ScheduledTaskPrincipal -UserId $identity -LogonType Interactive -RunLevel Limited
  $options = New-ScheduledTaskSettingsSet -MultipleInstances IgnoreNew -ExecutionTimeLimit ([TimeSpan]::Zero) -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries
  Register-ScheduledTask -TaskName $searchTaskName -Action $action -Trigger $trigger -Principal $principal -Settings $options -Force -ErrorAction Stop | Out-Null
  Start-ScheduledTask -TaskName $searchTaskName -ErrorAction Stop
}
function Request-SearchRefresh {
  [void][IO.Directory]::CreateDirectory($searchDataPath)
  [IO.File]::WriteAllText((Join-Path $searchDataPath 'refresh.request'),'1')
  $task = Get-ScheduledTask -TaskName $searchTaskName -ErrorAction SilentlyContinue
  if ($task) { if ($task.State -ne 'Running') { Start-ScheduledTask -TaskName $searchTaskName -ErrorAction Stop } }
  else { $p = Start-SearchProcess 'scan'; $p.Dispose() }
}
function Show-SearchConfiguration {
  $config = Get-SearchConfiguration
  $dialog = [Windows.Forms.Form]::new()
  $dialog.Text = '検索インデックス設定'; $dialog.Size = [Drawing.Size]::new(650,660); $dialog.StartPosition = 'CenterParent'; $dialog.Font=$form.Font
  $panel = [Windows.Forms.FlowLayoutPanel]::new(); $panel.Dock='Fill'; $panel.FlowDirection='TopDown'; $panel.WrapContents=$false; $panel.AutoScroll=$true
  $dialog.Controls.Add($panel)
  $label = [Windows.Forms.Label]::new(); $label.AutoSize=$true; $label.Text='ファイル検索対象 (1行1フォルダ、UNC可)'; $panel.Controls.Add($label)
  $files = [Windows.Forms.TextBox]::new(); $files.Multiline=$true; $files.ScrollBars='Vertical'; $files.Size=[Drawing.Size]::new(570,90); $files.Lines=[string[]]@($config.fileRoots); $panel.Controls.Add($files)
  $label = [Windows.Forms.Label]::new(); $label.AutoSize=$true; $label.Text='Grep検索対象 (1行1フォルダ、UNC可)'; $panel.Controls.Add($label)
  $grep = [Windows.Forms.TextBox]::new(); $grep.Multiline=$true; $grep.ScrollBars='Vertical'; $grep.Size=[Drawing.Size]::new(570,90); $grep.Lines=[string[]]@($config.grepRoots); $panel.Controls.Add($grep)
  $consent = [Windows.Forms.CheckBox]::new(); $consent.AutoSize=$true; $consent.Text='文書の本文をローカルに保存することを許可する'; $consent.Checked=[bool]$config.allowContentCache; $panel.Controls.Add($consent)
  $warning = [Windows.Forms.Label]::new(); $warning.AutoSize=$true; $warning.MaximumSize=[Drawing.Size]::new(570,0); $warning.Text='キャッシュは暗号化されません。権限変更・切断後も古い情報が残る場合があります。許可されたデータのみ登録し、不要になったら停止してキャッシュを消去してください。'; $panel.Controls.Add($warning)
  $watch = [Windows.Forms.CheckBox]::new(); $watch.AutoSize=$true; $watch.Text='変更通知による更新を有効にする'; $watch.Checked=($config.watchChanges -ne $false); $panel.Controls.Add($watch)
  $numbers = @{}
  foreach ($def in @(@('intervalMinutes','更新間隔 (分)',1,1440),@('maxFileMB','本文抽出の最大ファイルサイズ (MB)',1,200),@('maxCacheMB','キャッシュ容量の目安上限 (MB)',64,100000),@('scanDelayMs','走査待機 (ms/項目)',0,1000),@('maxResults','最大検索件数',1,10000))) {
    $line = [Windows.Forms.FlowLayoutPanel]::new(); $line.AutoSize=$true; $line.WrapContents=$false
    $label = [Windows.Forms.Label]::new(); $label.Text=$def[1]; $label.Width=330; $label.TextAlign='MiddleLeft'; $line.Controls.Add($label)
    $n = [Windows.Forms.NumericUpDown]::new(); $n.Minimum=$def[2]; $n.Maximum=$def[3]; $n.Value=[Math]::Min($n.Maximum,[Math]::Max($n.Minimum,[decimal]$config.($def[0]))); $line.Controls.Add($n); $numbers[$def[0]]=$n; $panel.Controls.Add($line)
  }
  $save = New-WinToolsButton '保存'; $save.DialogResult='OK'; $panel.Controls.Add($save); $dialog.AcceptButton=$save
  Set-WinToolsControlTheme -Control $dialog -Theme $theme
  try {
    if ($dialog.ShowDialog($form) -eq 'OK') {
      $config.fileRoots = @($files.Lines | ForEach-Object { $_.Trim() } | Where-Object { $_ })
      $config.grepRoots = @($grep.Lines | ForEach-Object { $_.Trim() } | Where-Object { $_ })
      foreach ($root in @($config.fileRoots)+@($config.grepRoots)) {
        if ($root -notmatch '^(?:[A-Za-z]:\\|\\\\[^\\]+\\[^\\]+)') { throw ('絶対パスまたは UNC を入力してください: '+$root) }
      }
      $config.allowContentCache=$consent.Checked
      $config | Add-Member -NotePropertyName watchChanges -NotePropertyValue $watch.Checked -Force
      foreach ($key in $numbers.Keys) { $config.$key=[int]$numbers[$key].Value }
      Save-SearchConfiguration $config
      # Running requests may contain results from the old configuration; discard them.
      foreach ($sv in $searchViews.Values) { $sv.Revision++; $sv.Due=[datetime]::MaxValue; $sv.List.Items.Clear(); $sv.Preview.Clear(); $sv.Status.Text='設定を更新しました。再検索してください。' }
      $searchSettingsMessage.Text='保存しました。必要に応じて更新またはキャッシュ消去を実行してください。'
    }
  } finally { $dialog.Dispose() }
}
function New-SearchTab {
  param($Page,[string]$Mode)
  $grid = [Windows.Forms.TableLayoutPanel]::new(); $grid.Dock='Fill'; $grid.ColumnCount=1; $grid.RowCount=5
  foreach ($style in @('AutoSize','AutoSize','Percent','AutoSize','AutoSize')) {
    if ($style -eq 'Percent') { [void]$grid.RowStyles.Add([Windows.Forms.RowStyle]::new('Percent',100)) } else { [void]$grid.RowStyles.Add([Windows.Forms.RowStyle]::new('AutoSize')) }
  }
  $Page.Controls.Add($grid)
  $top = New-WinToolsFieldPanel; $inputBox=Add-WinToolsField $top '検索 (ext:pdf 等)'; $go=New-WinToolsButton '検索'; $top.Controls.Add($go,2,0); $grid.Controls.Add($top,0,0)
  $filters=[Windows.Forms.FlowLayoutPanel]::new(); $filters.AutoSize=$true; $filters.Dock='Fill'; $filters.WrapContents=$true
  $filterButton=New-WinToolsButton '詳細フィルター'; $filterButton.Tag=$Mode; $filters.Controls.Add($filterButton)
  $sort=[Windows.Forms.ComboBox]::new(); $sort.DropDownStyle='DropDownList'; $sort.Width=110; $sort.Items.AddRange(@('名前','パス','更新日時','サイズ')); $sort.SelectedIndex=0; $sort.Tag=$Mode; $filters.Controls.Add($sort)
  $desc=[Windows.Forms.CheckBox]::new(); $desc.Text='降順'; $desc.AutoSize=$true; $desc.Tag=$Mode; $filters.Controls.Add($desc)
  $grid.Controls.Add($filters,0,1)
  $results = [Windows.Forms.ListView]::new(); $results.Dock='Fill'; $results.View='Details'; $results.FullRowSelect=$true; $results.MultiSelect=$false; $results.HideSelection=$false
  [void]$results.Columns.Add('名前',210); [void]$results.Columns.Add('パス',400)
  if ($Mode -eq 'grep') { [void]$results.Columns.Add('位置',130); [void]$results.Columns.Add('一致箇所',380) }
  else { [void]$results.Columns.Add('更新日時',145); [void]$results.Columns.Add('サイズ',90) }
  $grid.Controls.Add($results,0,2)
  $preview = [Windows.Forms.RichTextBox]::new(); $preview.ReadOnly=$true; $preview.Height=75; $preview.Dock='Fill'; $preview.DetectUrls=$false; $grid.Controls.Add($preview,0,3)
  $bottom = [Windows.Forms.FlowLayoutPanel]::new(); $bottom.AutoSize=$true; $bottom.WrapContents=$true
  foreach ($action in @('開く','フォルダを開く','パスをコピー','一時保存して開く')) {
    $button = New-WinToolsButton $action; $button.Tag=@{Mode=$Mode;Action=$action}; $button.add_Click({ param($sender,$e) Invoke-SearchSelection $sender.Tag.Mode $sender.Tag.Action }); $bottom.Controls.Add($button)
  }
  $info = [Windows.Forms.Label]::new(); $info.AutoSize=$true; $info.MaximumSize=[Drawing.Size]::new(650,0); $info.Text='キャッシュ検索 (未更新・権限変更の可能性あり)。設定から検索元を登録。'; $bottom.Controls.Add($info); $grid.Controls.Add($bottom,0,4)
  $timer=[Windows.Forms.Timer]::new(); $timer.Interval=120; $timer.Tag=$Mode
  $state=@{Mode=$Mode;Input=$inputBox;List=$results;Preview=$preview;Status=$info;Timer=$timer;Process=$null;Request=$null;Output=$null;Revision=0;RunningRevision=-1;Due=[datetime]::MaxValue;Go=$go;Sort=$sort;Descending=$desc;Filter=@{};ActiveQuery=''}
  $searchViews[$Mode]=$state; $inputBox.Tag=$Mode; $go.Tag=$Mode; $results.Tag=$Mode
  $filterButton.add_Click({param($sender,$e) Show-SearchFilters $searchViews[$sender.Tag]})
  $sort.add_SelectedIndexChanged({param($sender,$e) Request-SearchView $searchViews[$sender.Tag]})
  $desc.add_CheckedChanged({param($sender,$e) Request-SearchView $searchViews[$sender.Tag]})
  $results.add_ColumnClick({param($sender,$e) $s=$searchViews[$sender.Tag]; $idx=if($e.Column -lt 2){$e.Column}elseif($s.Mode -eq 'files'){$e.Column}else{-1}; if($idx -ge 0){if($s.Sort.SelectedIndex -eq $idx){$s.Descending.Checked=-not $s.Descending.Checked}else{$s.Sort.SelectedIndex=$idx}}})
  $inputBox.add_TextChanged({ param($sender,$e) $s=$searchViews[$sender.Tag]; $s.Revision++; $s.List.Items.Clear(); $s.Preview.Clear(); $s.Due=[datetime]::UtcNow.AddMilliseconds(350); $s.Timer.Start() })
  $inputBox.add_KeyDown({ param($sender,$e) if ($e.KeyCode -eq 'Enter') { $s=$searchViews[$sender.Tag]; $s.Revision++; $s.Due=[datetime]::UtcNow; $s.Timer.Start(); $e.SuppressKeyPress=$true } })
  $go.add_Click({ param($sender,$e) $s=$searchViews[$sender.Tag]; $s.Revision++; $s.Due=[datetime]::UtcNow; $s.Timer.Start() })
  $results.add_ItemActivate({ param($sender,$e) Invoke-SearchSelection $sender.Tag '開く' })
  $results.add_SelectedIndexChanged({ param($sender,$e) Show-SearchPreview $searchViews[$sender.Tag] })
  $timer.add_Tick({ param($sender,$e) Update-SearchView $searchViews[$sender.Tag] })
}
function Request-SearchView {
  param($State)
  $State.Revision++; $State.Due=[datetime]::UtcNow; $State.Timer.Start()
}
function Show-SearchPreview {
  param($State)
  $box=$State.Preview; $box.Clear()
  if (-not $State.List.SelectedItems.Count) { return }
  $r=$State.List.SelectedItems[0].Tag
  $box.Text=$r.path + "`r`n" + $r.location + ' ' + $r.body
  foreach ($term in ($State.ActiveQuery -split '\s+' | Where-Object { $_ -and $_ -notmatch '^ext:' })) {
    $start=0
    while ($start -lt $box.TextLength) {
      $pos=$box.Text.IndexOf($term,$start,[StringComparison]::OrdinalIgnoreCase)
      if ($pos -lt 0) { break }
      $box.Select($pos,$term.Length); $box.SelectionBackColor=[Drawing.Color]::Gold; $box.SelectionColor=[Drawing.Color]::Black; $start=$pos+$term.Length
    }
  }
  $box.Select(0,0); $box.ScrollToCaret()
}
function Show-SearchFilters {
  param($State)
  $d=[Windows.Forms.Form]::new(); $d.Text='詳細フィルター'; $d.Size=[Drawing.Size]::new(550,490); $d.StartPosition='CenterParent'; $d.Font=$form.Font
  $panel=[Windows.Forms.FlowLayoutPanel]::new(); $panel.Dock='Fill'; $panel.FlowDirection='TopDown'; $panel.WrapContents=$false; $panel.AutoScroll=$true; $d.Controls.Add($panel)
  $fields=@{}
  foreach ($pair in @(@('extension','拡張子 (例: xlsx)'),@('path','パスに含む文字'),@('source','検索元 (登録した絶対パス)'),@('minBytes','最小サイズ (byte)'),@('maxBytes','最大サイズ (byte)'),@('modifiedAfter','更新日 開始 (yyyy-MM-dd)'),@('modifiedBefore','更新日 終了 (yyyy-MM-dd、当日を含む)'))) {
    $label=[Windows.Forms.Label]::new(); $label.Text=$pair[1]; $label.AutoSize=$true; $panel.Controls.Add($label)
    $field=[Windows.Forms.TextBox]::new(); $field.Width=480; $field.Text=[string]$State.Filter[$pair[0]]; $fields[$pair[0]]=$field; $panel.Controls.Add($field)
  }
  $kind=[Windows.Forms.ComboBox]::new(); $kind.DropDownStyle='DropDownList'; $kind.Items.AddRange(@('すべて','ファイル','フォルダ')); $kind.SelectedIndex=0; if($State.Filter.kind -eq 'file'){$kind.SelectedIndex=1}elseif($State.Filter.kind -eq 'folder'){$kind.SelectedIndex=2}; $panel.Controls.Add($kind)
  $save=New-WinToolsButton '適用'; $save.DialogResult='OK'; $panel.Controls.Add($save); $d.AcceptButton=$save
  $clear=New-WinToolsButton 'クリア'; $clear.DialogResult='Retry'; $panel.Controls.Add($clear)
  Set-WinToolsControlTheme -Control $d -Theme $theme
  try { $answer=$d.ShowDialog($form); if($answer -eq 'Retry'){$State.Filter=@{};Request-SearchView $State;return}; if($answer -ne 'OK'){return}; $f=@{}; foreach($key in $fields.Keys){$v=$fields[$key].Text.Trim();if($v){$f[$key]=$v}}; if($kind.SelectedIndex -eq 1){$f.kind='file'}elseif($kind.SelectedIndex -eq 2){$f.kind='folder'}
    foreach($key in @('minBytes','maxBytes')){if($f.ContainsKey($key)){ $n=[long]0; if(-not [long]::TryParse($f[$key],[ref]$n) -or $n -lt 0){throw 'サイズは0以上の整数で指定してください。'} }}
    foreach($key in @('modifiedAfter','modifiedBefore')){if($f.ContainsKey($key)){[void][datetime]::ParseExact($f[$key],'yyyy-MM-dd',[Globalization.CultureInfo]::InvariantCulture)}}
    $State.Filter=$f; Request-SearchView $State
  } catch { [void][Windows.Forms.MessageBox]::Show($d,$_.Exception.Message,'入力エラー') } finally {$d.Dispose()}
}
function Clear-SearchRequest {
  param($State)
  if ($State.Process) { $State.Process.Dispose(); $State.Process=$null }
  foreach ($p in @($State.Request,$State.Output)) { if ($p) { Remove-Item -LiteralPath $p -Force -ErrorAction SilentlyContinue } }
  $State.Request=$null; $State.Output=$null
}
function Update-SearchView {
  param($State)
  if ($State.Process) {
    if (-not $State.Process.HasExited) { return }
    try {
      if ($State.RunningRevision -eq $State.Revision) {
        $data=Get-Content -LiteralPath $State.Output -Raw -Encoding UTF8 -ErrorAction Stop | ConvertFrom-Json -ErrorAction Stop
        if ($data.error) { throw $data.error }
        $State.List.BeginUpdate()
        try {
          $State.List.Items.Clear()
          foreach ($r in @($data.rows)) {
            if ($null -eq $r) { continue }
            $item=$State.List.Items.Add([string]$r.name); [void]$item.SubItems.Add([string]$r.path); $item.Tag=$r
            if ($State.Mode -eq 'grep') { [void]$item.SubItems.Add([string]$r.location); [void]$item.SubItems.Add([string]$r.body) }
            else { [void]$item.SubItems.Add([DateTimeOffset]::FromUnixTimeSeconds([long][Math]::Floor($r.mtime/1000000000)).LocalDateTime.ToString('yyyy-MM-dd HH:mm:ss')); [void]$item.SubItems.Add([string]$r.size) }
          }
        } finally { $State.List.EndUpdate() }
        $notes=@($data.states | ForEach-Object { $_.root + ': ' + $_.status + ' (' + [DateTimeOffset]::FromUnixTimeSeconds([long]$_.updated).LocalDateTime.ToString('MM-dd HH:mm') + ')'  }) -join ' / '
        $State.Status.Text="表示 $($State.List.Items.Count) 件 / DB $($data.count) 件 (上限あり) — $notes"
      }
    } catch { $State.Status.Text='検索エラー: '+$_.Exception.Message } finally { Clear-SearchRequest $State }
  }
  if ([datetime]::UtcNow -lt $State.Due) { if ($State.Due -eq [datetime]::MaxValue) { $State.Timer.Stop() }; return }
  $State.Due=[datetime]::MaxValue
  $State.List.Items.Clear(); $State.Preview.Clear()
  try {
    $dir=Join-Path $searchDataPath 'requests'; [void][IO.Directory]::CreateDirectory($dir)
    $id=[guid]::NewGuid().ToString('N'); $State.Request=Join-Path $dir ($id+'.json'); $State.Output=Join-Path $dir ($id+'.result.json')
    $req=@{mode=$State.Mode;query=$State.Input.Text;sort=@('name','path','modified','size')[$State.Sort.SelectedIndex];descending=$State.Descending.Checked}
    foreach($key in $State.Filter.Keys){$value=$State.Filter[$key];if($key -in @('minBytes','maxBytes')){$value=[long]$value}elseif($key -in @('modifiedAfter','modifiedBefore')){$date=[datetime]::ParseExact($value,'yyyy-MM-dd',[Globalization.CultureInfo]::InvariantCulture);if($key -eq 'modifiedBefore'){$date=$date.AddDays(1)};$value=([DateTimeOffset]::new($date)).ToUnixTimeSeconds()};$req[$key]=$value}
    $State.ActiveQuery=$State.Input.Text
    [IO.File]::WriteAllText($State.Request, ($req | ConvertTo-Json -Compress), [Text.UTF8Encoding]::new($false))
    $State.RunningRevision=$State.Revision
    $State.Process=Start-SearchProcess 'query' $State.Request $State.Output; $State.Status.Text='検索中…'
  } catch { $State.Status.Text=$_.Exception.Message; Clear-SearchRequest $State; $State.Timer.Stop() }
}
function Invoke-SearchSelection {
  param([string]$Mode,[string]$Action)
  $state=$searchViews[$Mode]; if (-not $state.List.SelectedItems.Count) { return }
  $path=[string]$state.List.SelectedItems[0].Tag.path
  try {
    switch ($Action) {
      'パスをコピー' { [Windows.Forms.Clipboard]::SetText($path) }
      '開く' { if (-not (Test-Path -LiteralPath $path)) { throw 'ファイルにアクセスできません。' }; Invoke-Item -LiteralPath $path }
      'フォルダを開く' { $parent=Split-Path -Parent $path; Invoke-Item -LiteralPath $parent }
      '一時保存して開く' { & (Join-Path $RepositoryRoot 'tools\temporary-save\Copy-TemporaryItem.ps1') -LiteralPath $path -Open | Out-Null }
    }
  } catch { $state.Status.Text=$_.Exception.Message }
}
# Construct each search view only when its tab is first selected.
function Initialize-SearchTab {
  param($Page, [string]$Mode)
  if ($searchViews.ContainsKey($Mode)) { return }
  $Page.SuspendLayout()
  try {
    New-SearchTab $Page $Mode
    Set-WinToolsControlTheme -Control $Page -Theme $theme
  } catch {
    if ($searchViews.ContainsKey($Mode)) {
      $searchViews[$Mode].Timer.Dispose()
      $searchViews.Remove($Mode)
    }
    foreach ($control in @($Page.Controls)) { $control.Dispose() }
    throw
  } finally { $Page.ResumeLayout($true) }
}
$searchSettingsActions=[Windows.Forms.FlowLayoutPanel]::new(); $searchSettingsActions.AutoSize=$true; $searchSettingsActions.WrapContents=$true
foreach ($action in @('検索元・設定','今すぐ更新','自動更新を登録','自動更新を解除','キャッシュ消去')) {
  $b=New-WinToolsButton $action; $b.Tag=$action; $searchSettingsActions.Controls.Add($b)
  $b.add_Click({ param($sender,$e)
    try {
      switch ($sender.Tag) {
        '検索元・設定' { Show-SearchConfiguration }
        '今すぐ更新' { Request-SearchRefresh; $searchSettingsMessage.Text='更新を要求しました。検索タブで状態を確認できます。' }
        '自動更新を登録' { Register-SearchIndexer; $searchSettingsMessage.Text='現在のユーザーでログオン時自動更新を登録しました。' }
        '自動更新を解除' { Stop-ScheduledTask -TaskName $searchTaskName -ErrorAction SilentlyContinue; Unregister-ScheduledTask -TaskName $searchTaskName -Confirm:$false -ErrorAction Stop; $searchSettingsMessage.Text='自動更新を解除しました。' }
        'キャッシュ消去' {
          if ([Windows.Forms.MessageBox]::Show($form,'自動更新を解除し、走査が終わったことを確認しましたか？検索キャッシュを消去します。','確認','YesNo','Warning') -ne 'Yes') { return }
          if (Get-ScheduledTask -TaskName $searchTaskName -ErrorAction SilentlyContinue) { throw '先に自動更新を解除してください。' }
          $p=Start-SearchProcess 'purge'; $p.WaitForExit(10000) | Out-Null
          if (-not $p.HasExited -or $p.ExitCode -ne 0) { $p.Dispose(); throw '消去できませんでした。走査終了後に再試行してください。' }; $p.Dispose()
          foreach ($sv in $searchViews.Values) { $sv.Revision++; $sv.Due=[datetime]::MaxValue; $sv.List.Items.Clear(); $sv.Preview.Clear() }
          $searchSettingsMessage.Text='キャッシュを消去しました。'
        }
      }
    } catch { $searchSettingsMessage.Text=$_.Exception.Message }
  })
}
Add-PaletteRow '検索インデックス' $searchSettingsActions
$searchSettingsMessage=[Windows.Forms.Label]::new(); $searchSettingsMessage.AutoSize=$true; $searchSettingsMessage.MaximumSize=[Drawing.Size]::new(440,0); $searchSettingsMessage.Text='配布用 ZIP の bin\WinTools.Search.exe を使用します。Python・SDK は不要です。'; Add-PaletteRow '検索状態' $searchSettingsMessage
$tabs.add_SelectedIndexChanged({
  if ($tabs.SelectedTab -eq $launchPage) { $form.AcceptButton=$open }
  elseif ($tabs.SelectedTab -in @($fileSearchPage, $grepSearchPage)) {
    $form.AcceptButton=$null
    try {
      $mode = if ($tabs.SelectedTab -eq $fileSearchPage) { 'files' } else { 'grep' }
      Initialize-SearchTab $tabs.SelectedTab $mode
      $form.AcceptButton=$searchViews[$mode].Go
    } catch {
      [void][Windows.Forms.MessageBox]::Show($form,$_.Exception.Message,'検索画面の初期化','OK','Error')
      $tabs.SelectedTab=$launchPage
    }
  }
  else { $form.AcceptButton=$null }
})
$form.add_FormClosed({ foreach ($sv in $searchViews.Values) { $sv.Timer.Stop(); $sv.Timer.Dispose(); if ($sv.Process -and -not $sv.Process.HasExited) { try { $sv.Process.Kill(); $sv.Process.WaitForExit(1000) | Out-Null } catch {} }; Clear-SearchRequest $sv } })
