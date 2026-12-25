# Owner-private Q2 transport/typed observations. Not an entrypoint or admission proof.
# No queue mutation, caller URL, environment override, native/provider fallback or POST retry.
function Read-WishCorrectionJson([byte[]]$Bytes) {
    if (!$Bytes -or $Bytes.Length -gt 131072) { throw 'CorrectionResponseSize' }
    $options=[System.Text.Json.JsonDocumentOptions]::new()
    $options.MaxDepth=16
    $document=$null
    try {
        $document=[System.Text.Json.JsonDocument]::Parse([ReadOnlyMemory[byte]]::new($Bytes),$options)
        Assert-WishCorrectionJsonNode $document.RootElement
        if ($document.RootElement.ValueKind -ne [System.Text.Json.JsonValueKind]::Object) { throw 'CorrectionResponseType' }
        return $document
    } catch {
        if ($document) { $document.Dispose() }
        throw 'CorrectionResponseInvalid'
    }
}
function Assert-WishCorrectionJsonNode([System.Text.Json.JsonElement]$Node) {
    switch ($Node.ValueKind.ToString()) {
        'Object' {
            $names=[Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
            $count=0
            foreach ($property in $Node.EnumerateObject()) {
                if (++$count -gt 128 -or $property.Name.Length -gt 128 -or !$names.Add($property.Name)) { throw 'CorrectionResponseObject' }
                Assert-WishCorrectionJsonNode $property.Value
            }
        }
        'Array' {
            if ($Node.GetArrayLength() -gt 128) { throw 'CorrectionResponseArray' }
            foreach ($element in $Node.EnumerateArray()) { Assert-WishCorrectionJsonNode $element }
        }
        'String' { if ($Node.GetString().Length -gt 16384) { throw 'CorrectionResponseString' } }
    }
}
function Get-WishCorrectionNode([System.Text.Json.JsonElement]$Node,[string]$Name,[string]$Kind) {
    $value=[System.Text.Json.JsonElement]::new()
    if ($Node.ValueKind.ToString() -cne 'Object' -or !$Node.TryGetProperty($Name,[ref]$value) -or $value.ValueKind.ToString() -cne $Kind) { throw 'CorrectionResponseField' }
    return $value
}
function Get-WishCorrectionString($Node,[string]$Name,[int]$Max=4096) {
    $value=(Get-WishCorrectionNode $Node $Name 'String').GetString()
    if ([string]::IsNullOrWhiteSpace($value) -or $value.Length -gt $Max) { throw 'CorrectionResponseString' }
    return $value
}
function Assert-WishCorrectionValue($Node,[string]$Name,[string]$Expected) {
    if ((Get-WishCorrectionString $Node $Name) -cne $Expected) { throw 'CorrectionResponseIdentity' }
}
function Get-WishCorrectionTime($Node,[string]$Name,[DateTimeOffset]$Now,[switch]$Fresh) {
    $text=Get-WishCorrectionString $Node $Name 64
    $value=[DateTimeOffset]::MinValue
    # Explicit string[] selects the formats overload in PowerShell, rather than
    # coercing an object[] to one format string. STJ UTC ISO profile only.
    [string[]]$formats=@("yyyy-MM-dd'T'HH:mm:ssK","yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK")
    if ($text -cnotmatch '\A\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d{1,7})?(?:Z|\+00:00)\z' -or ![DateTimeOffset]::TryParseExact($text,$formats,[Globalization.CultureInfo]::InvariantCulture,[Globalization.DateTimeStyles]::None,[ref]$value) -or $value.Offset -ne [TimeSpan]::Zero -or $value -gt $Now -or $value -lt [DateTimeOffset]::UnixEpoch -or ($Fresh -and $value -lt $Now.AddSeconds(-60))) { throw 'CorrectionResponseTime' }
    return $value
}
function Assert-WishCorrectionAddress($Node,$Address) {
    Assert-WishCorrectionValue $Node 'projectId' $Address.projectId
    Assert-WishCorrectionValue $Node 'linkId' $Address.externalLinkId
}
function Test-WishCorrectionDirectory([string]$Left,[string]$Right) {
    try {
        if (![IO.Path]::IsPathFullyQualified($Left) -or ![IO.Path]::IsPathFullyQualified($Right)) { return $false }
        return [StringComparer]::OrdinalIgnoreCase.Equals([IO.Path]::GetFullPath($Left).TrimEnd('\','/'),[IO.Path]::GetFullPath($Right).TrimEnd('\','/'))
    } catch { return $false }
}
function Read-WishCorrectionLink([byte[]]$Bytes,$Address,[DateTimeOffset]$Now) {
    $document=Read-WishCorrectionJson $Bytes
    try {
        $root=$document.RootElement
        Assert-WishCorrectionAddress $root $Address
        $observed=Get-WishCorrectionTime $root 'observedAt' $Now -Fresh
        $session=Get-WishCorrectionNode $root 'session' 'Object'
        Assert-WishCorrectionValue $session 'sessionId' $Address.originalSession
        $directory=Get-WishCorrectionString $session 'directory'
        if (!(Test-WishCorrectionDirectory $directory $Address.originalWorktree)) { throw 'CorrectionDirectoryMismatch' }
        # Preserve EXACT protected link string, not FullPath/NativeDirectory/caller text.
        return [pscustomobject]@{directory=$directory;observedAt=$observed.ToString('o')}
    } finally { $document.Dispose() }
}
function Read-WishCorrectionFacts([byte[]]$Bytes,$Address,[DateTimeOffset]$Now) {
    $document=Read-WishCorrectionJson $Bytes
    try {
        $root=$document.RootElement
        Assert-WishCorrectionValue $root 'contract' 'external-chat-workturn-facts-v1'
        $null=Get-WishCorrectionNode $root 'complete' 'True'
        $pending=Get-WishCorrectionNode $root 'pending' 'Object'
        Assert-WishCorrectionValue $pending 'contract' 'external-chat-pending-facts-v1'
        Assert-WishCorrectionAddress $pending $Address
        Assert-WishCorrectionValue $pending 'sessionId' $Address.originalSession
        $directory=Get-WishCorrectionString $pending 'confirmedDirectory'
        if (!(Test-WishCorrectionDirectory $directory $Address.originalWorktree)) { throw 'CorrectionDirectoryMismatch' }
        Assert-WishCorrectionValue $pending 'nativeState' 'Idle'
        Assert-WishCorrectionValue $pending 'code' 'Observed'
        $null=Get-WishCorrectionNode $pending 'complete' 'True'
        $null=Get-WishCorrectionNode $pending 'pending' 'False'
        $started=Get-WishCorrectionTime $pending 'startedAt' $Now -Fresh
        $finished=Get-WishCorrectionTime $pending 'finishedAt' $Now -Fresh
        if ($finished -lt $started) { throw 'CorrectionObservationOrder' }
        foreach ($name in 'questions','permissions','queuedInput') {
            $source=Get-WishCorrectionNode $pending $name 'Object'
            Assert-WishCorrectionValue $source 'state' 'Observed'
            Assert-WishCorrectionValue $source 'code' 'Observed'
            $null=Get-WishCorrectionNode $source 'pending' 'False'
            $at=Get-WishCorrectionTime $source 'observedAt' $Now -Fresh
            if ($at -lt $started -or $at -gt $finished) { throw 'CorrectionObservationOrder' }
        }
        $terminal=Get-WishCorrectionNode $root 'terminal' 'Object'
        Assert-WishCorrectionValue $terminal 'state' 'Observed'
        Assert-WishCorrectionValue $terminal 'code' 'Observed'
        Assert-WishCorrectionValue $terminal 'outcome' 'succeeded'
        Assert-WishCorrectionValue $terminal 'finish' 'stop'
        $idle=Get-WishCorrectionString $terminal 'latestIdleId' 200
        $assistant=Get-WishCorrectionString $terminal 'precedingAssistantId' 200
        if ($idle -cnotmatch '\Amsg_[^\p{Cc}]+\z' -or $assistant -cnotmatch '\Amsg_[^\p{Cc}]+\z' -or $idle -ceq $assistant) { throw 'CorrectionBoundaryIdentity' }
        $created=(Get-WishCorrectionNode $terminal 'idleCreated' 'Number').GetDouble()
        $completed=(Get-WishCorrectionNode $terminal 'assistantCompleted' 'Number').GetDouble()
        if (![double]::IsFinite($created) -or ![double]::IsFinite($completed) -or $completed -le 0 -or $created -lt $completed -or $created -gt $Now.ToUnixTimeMilliseconds()) { throw 'CorrectionBoundaryTime' }
        $observed=Get-WishCorrectionTime $terminal 'observedAt' $Now -Fresh
        if ($observed -lt $started -or $observed -gt $finished) { throw 'CorrectionObservationOrder' }
        return [pscustomobject]@{expectedIdleId=$idle;expectedAssistantId=$assistant;startedAt=$started.ToString('o');finishedAt=$finished.ToString('o');terminalObservedAt=$observed.ToString('o');idleCreated=$created;assistantCompleted=$completed}
    } finally { $document.Dispose() }
}
function Get-WishCorrectionFingerprint($Address,$Delivery) {
    [string[]]$tuple=@('external-chat-conditional-continuation-v1','development-chat',$Address.projectId,$Address.externalLinkId,$Address.originalSession,$Delivery.directory,$Delivery.requestId,$Delivery.nativeMessageId,$Delivery.expectedIdleId,$Delivery.expectedAssistantId,$Delivery.text)
    $json=[System.Text.Json.JsonSerializer]::Serialize[string[]]($tuple,[System.Text.Json.JsonSerializerOptions]::new())
    return [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($json)))
}
function Read-WishCorrectionReceipt([byte[]]$Bytes,$Address,$Delivery,[DateTimeOffset]$Now) {
    $document=Read-WishCorrectionJson $Bytes
    try {
        $root=$document.RootElement
        Assert-WishCorrectionValue $root 'contract' 'external-chat-conditional-continuation-v1'
        Assert-WishCorrectionAddress $root $Address
        Assert-WishCorrectionValue $root 'sessionId' $Address.originalSession
        foreach ($field in 'requestId','nativeMessageId','expectedIdleId','expectedAssistantId','payloadFingerprint') {
            Assert-WishCorrectionValue $root $field $Delivery.$field
        }
        $at=Get-WishCorrectionTime $root 'observedAt' $Now
        $prepared=[DateTimeOffset]::Parse($Delivery.preparedAt,[Globalization.CultureInfo]::InvariantCulture)
        if ($at -lt $prepared) { throw 'CorrectionReceiptTime' }
        $state=Get-WishCorrectionString $root 'state' 32
        $code=Get-WishCorrectionString $root 'code' 64
        $proof=Get-WishCorrectionString $root 'proofSource' 32
        $result='Unknown'
        if ($state -ceq 'Sent') {
            $null=Get-WishCorrectionNode $root 'mayExecute' 'True'
            if ($code -cne 'ExactOriginalAccepted' -or $proof -cnotin @('PromptAck','MessageGet','InboxGet')) { throw 'CorrectionReceiptEvidence' }
            $result='Sent'
        } elseif ($state -ceq 'NotSent') {
            $null=Get-WishCorrectionNode $root 'mayExecute' 'False'
            if ($proof -cne 'Journal' -or $code -cnotin @('BoundaryAlreadyReserved','ReadQueueFull','NativeIdentityUnknown','NativeProjectUnknown','NativeProjectChanged','NativeDirectoryChanged','ExpectedBoundaryNotClear','ObservationExpired','NativeIdentityChanged','ContinuationNotSupported','PreSubmitUnconfirmed')) { throw 'CorrectionReceiptEvidence' }
            $result='NotSent'
        } else {
            $null=Get-WishCorrectionNode $root 'mayExecute' 'True'
            if ($state -cnotin @('Recorded','Submitting','Unknown')) { throw 'CorrectionReceiptState' }
            # Unknown diagnostics are local/static, not arbitrary remote text.
            $code='OriginalAcceptanceUnknown';$proof='None'
        }
        return [pscustomobject]@{contract='external-chat-conditional-continuation-v1';state=$result;code=$code;mayExecute=($result -cne 'NotSent');proofSource=$proof;observedAt=$at.ToString('o');requestId=$Delivery.requestId;payloadFingerprint=$Delivery.payloadFingerprint}
    } finally { $document.Dispose() }
}
function New-WishCorrectionHttpHandler {
    $handler=[Net.Http.HttpClientHandler]::new()
    $handler.AllowAutoRedirect=$false;$handler.UseProxy=$false;$handler.UseCookies=$false
    return $handler
}
function New-WishCorrectionHttpPhase {
    $handler=New-WishCorrectionHttpHandler
    $client=[Net.Http.HttpClient]::new($handler,$true)
    $client.Timeout=[Threading.Timeout]::InfiniteTimeSpan
    return [pscustomobject]@{client=$client;clock=[Diagnostics.Stopwatch]::StartNew();requests=0}
}
function Invoke-WishCorrectionHttp($Phase,$Address,[ValidateSet('Link','Facts','Submit','Receipt','Projects','Lookup')][string]$Operation,$Delivery) {
    # Private owner helper: only a durable Prepared->Sending winner may request Submit.
    # Production routing cannot be configured; fixtures exercise parser/handler separately.
    foreach ($field in $(if ($Operation -ceq 'Projects') { @() } elseif ($Operation -ceq 'Lookup') { @('projectId') } else { @('projectId','externalLinkId') })) {
        $id=[guid]::Empty
        if ($Address.$field -isnot [string] -or ![guid]::TryParseExact($Address.$field,'D',[ref]$id) -or $id -eq [guid]::Empty) { throw 'CorrectionAddressInvalid' }
    }
    if (++$Phase.requests -gt 2) { throw 'CorrectionPhaseRequestLimit' }
    $remaining=65000-$Phase.clock.Elapsed.TotalMilliseconds
    $limit=if ($Operation -ceq 'Submit') { 35000 } else { 30000 }
    if ($remaining -le 0) { throw 'CorrectionPhaseExpired' }
    $token=[Threading.CancellationTokenSource]::new([TimeSpan]::FromMilliseconds([Math]::Min($remaining,$limit)))
    $request=$null;$response=$null;$stream=$null;$buffer=$null
    try {
        $path="/api/plugins/development-chat/projects/$($Address.projectId)/external/links/$($Address.externalLinkId)"
        if ($Operation -ceq 'Projects') { $path='/api/projects' }
        if ($Operation -ceq 'Lookup') { $path="/api/plugins/development-chat/projects/$($Address.projectId)/external/existing-link?directory=$([uri]::EscapeDataString($Address.originalWorktree))&sessionId=$([uri]::EscapeDataString($Address.originalSession))" }
        if ($Operation -ceq 'Facts') { $path+='/workturn-facts' }
        if ($Operation -in @('Submit','Receipt')) {
            $id=[guid]::Empty
            if ($Delivery.requestId -isnot [string] -or ![guid]::TryParseExact($Delivery.requestId,'D',[ref]$id) -or $id -eq [guid]::Empty) { throw 'CorrectionRequestInvalid' }
            $path+='/continuations'
            if ($Operation -ceq 'Receipt') { $path+="/$($Delivery.requestId)" }
        }
        $method=if ($Operation -ceq 'Submit') { [Net.Http.HttpMethod]::Post } else { [Net.Http.HttpMethod]::Get }
        $request=[Net.Http.HttpRequestMessage]::new($method,[uri]("http://127.0.0.1:5207"+$path))
        if ($Operation -ceq 'Submit') {
            $body=[Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
            foreach ($field in 'requestId','text','expectedIdleId','expectedAssistantId') { $body.Add($field,$Delivery.$field) }
            $json=[System.Text.Json.JsonSerializer]::Serialize[Collections.Generic.Dictionary[string,string]]($body,[System.Text.Json.JsonSerializerOptions]::new())
            $request.Content=[Net.Http.StringContent]::new($json,[Text.Encoding]::UTF8,'application/json')
        }
        $response=$Phase.client.SendAsync($request,[Net.Http.HttpCompletionOption]::ResponseHeadersRead,$token.Token).GetAwaiter().GetResult()
        if (!$response.IsSuccessStatusCode -or $response.Content.Headers.ContentLength -gt 131072) { throw 'CorrectionTransportUnknown' }
        $stream=$response.Content.ReadAsStreamAsync($token.Token).GetAwaiter().GetResult()
        $buffer=[IO.MemoryStream]::new();$chunk=[byte[]]::new(8192)
        while (($read=$stream.ReadAsync($chunk,0,$chunk.Length,$token.Token).GetAwaiter().GetResult()) -gt 0) {
            if ($buffer.Length+$read -gt 131072) { throw 'CorrectionResponseSize' }
            $buffer.Write($chunk,0,$read)
        }
        return [pscustomobject]@{bytes=$buffer.ToArray()}
    } catch { throw 'CorrectionTransportUnknown' }
    finally {
        if ($buffer) { $buffer.Dispose() };if ($stream) { $stream.Dispose() }
        if ($response) { $response.Dispose() };if ($request) { $request.Dispose() };$token.Dispose()
    }
}
