(() => {
  const STORAGE_KEY = 'ciddock_lang_v1';
  const VALID_LANGS = ['zh', 'en'];

  const MESSAGES = {
    zh: {
      // Top bar & window controls
      'nav.downloads': '下载队列',
      'nav.history': '历史记录',
      'nav.gateways': '网关与安全',
      'theme.aria': '切换配色主题',
      'theme.ikb': '极简工作室 · 克莱因蓝 (IKB)',
      'theme.midnight': '深邃曜石 · 暗夜蓝 (Obsidian)',
      'theme.paper': '暖纸墨印 · 护眼米白 (Warm Paper)',
      'theme.orange': '工业信号橙 (Safety Orange)',
      'lang.toggleTitle': 'Switch to English',
      'lang.toggleText': 'EN',
      'win.min': '最小化',
      'win.max': '最大化 / 还原',
      'win.close': '关闭（下载中将自动进入系统托盘）',

      // Setup banner
      'setup.kicker': 'ACTION REQUIRED',
      'setup.title': '尚未配置专属 IPFS 网关与密钥',
      'setup.desc': '密钥通过 Windows DPAPI 当前账户加密落盘，仅经 HTTP 请求头鉴权，绝不暴露于链接与日志。',
      'setup.btn': '立即配置 →',

      // Hero dock
      'dock.label': '粘贴 CID / IPFS 链接 / IPNS（支持多行批量或文件夹）',
      'dock.placeholder': 'Qm... / bafy... / ipfs://... / https://.../ipfs/...（按 Enter 启动下载）',
      'dock.spec1': 'HTTP Range 并发',
      'dock.spec2': '魔数补后缀',
      'dock.spec3': '断点续传',
      'dock.paste': '粘贴剪贴板',
      'dock.start': '开始下载 →',
      'dock.probingBtn': '正在探测…',
      'dock.detected': '识别到 {n} 个 CID',

      // Telemetry
      'tele.kicker': 'LIVE THROUGHPUT',
      'tele.unlimited': '不限速',
      'tele.limited': '限速 {limit}',
      'tele.activeWorkers': '活跃 {active} 任务 · {workers}T',
      'tele.idle': '空闲 · 共 {total} 任务',
      'tele.idleZero': '空闲 · 0 任务',
      'tele.gwHeader': '{name} · Header',
      'tele.gwPublic': '{name} · 公开',
      'tele.gwUnset': '待配置网关',

      // Enqueue pending
      'enqueue.title': '正在连接专属网关并探测资源结构…',
      'enqueue.sub': '自动识别单文件与 UnixFS 多级目录并启动并发下载',

      // Queue toolbar
      'filter.all': '全部',
      'filter.active': '进行中',
      'filter.paused': '已暂停',
      'filter.done': '已完成',
      'filter.failed': '异常',
      'bulk.pauseAll': '全部暂停',
      'bulk.resumeAll': '全部继续',
      'bulk.clearDone': '清理已完成',

      // Empty queue
      'empty.title': '停靠区空闲，等待新的 CID 任务',
      'empty.subHtml': '粘贴后直接按 <kbd>Enter</kbd> 启动高速分段下载，目录 CID 将自动分组展开',

      // Task states & actions
      'task.queued': 'QUEUED · 等待调度',
      'task.probing': 'PROBING · 正在连接网关探测元数据',
      'task.receivedOnly': '已接收 {received}',
      'task.committing': 'COMMITTING · 正在校验魔数并原子落盘',
      'task.completed': '已完成 · {total}',
      'task.verifiedCommit': '校验落盘',
      'task.pausedWithTotal': '已暂停 · {received} / {total}',
      'task.pausedOnly': '已暂停 · {received}',
      'task.checkpointSaved': '断点已保留',
      'task.resumableWithTotal': '可续传 · {received} / {total}',
      'task.resumableOnly': '可续传 · {received}',
      'task.partSaved': '保留 .part 断点',
      'task.cancelled': '已取消',
      'task.failed': '下载失败',
      'task.etaSec': '剩余 {s} 秒',
      'task.etaMin': '剩余 {m} 分 {s} 秒',
      'task.resumableTag': '可续传',
      'task.verifiedTag': '✓ RAW 哈希已验',
      'task.verifiedTitle': '仅单块 CIDv1 raw 文件已做本地 SHA-256 校验（完整多块 CARv1 校验规划于 v1.0）',
      'task.btnPause': '暂停',
      'task.btnCancel': '取消',
      'task.btnReveal': '打开位置',
      'task.btnResume': '继续下载',
      'task.btnRetry': '重试',
      'task.btnRemoveTitle': '移除',
      'dir.summary': '已完成 {done} / {total} 个文件',
      'dir.openBtn': '打开目录',

      // History view
      'history.title': '下载历史',
      'history.desc': '历史记录仅保存脱敏 CID 与本地文件路径，绝不记录网关密钥',
      'history.clearBtn': '清空记录',
      'history.emptyTitle': '暂无已完成下载',
      'history.emptySub': '下载完成后会自动归档到这里，方便随时定位本地文件',

      // Gateways & Preferences view
      'gw.title': '网关与安全保险箱',
      'gw.desc': 'Windows DPAPI 当前用户绑定加密 · HTTP 请求头鉴权 · 跨源重定向拦截',
      'gw.exportDiag': '导出诊断包',
      'gw.exportDiagTitle': '导出脱敏日志、配置与环境版本用于排错',
      'gw.benchmarkBtn': '⚡ 测速选最快',
      'gw.benchmarkBtnBusy': '测速中…',
      'gw.benchmarkTitle': '并发测试内置公共 IPFS 网关延迟并自动选中最快节点',
      'gw.benchmarkHeader': '公共网关测速结果',
      'gw.benchmarkUnreachable': '不可达',
      'gw.benchmarkRateLimited': '限流 (429)',
      'gw.addBtn': '+ 新增网关',
      'gw.sec1': 'DPAPI CurrentUser 账户级静态加密',
      'gw.sec2': '默认 Header 鉴权 · URL 零密钥泄露',
      'gw.sec3': '日志与诊断包全链路自动 Scrub 脱敏',
      'gw.importKickerHtml': '✨ 手里只有一条带 <code>?pinataGatewayToken=</code> 的完整链接？',
      'gw.importToggle': '从完整链接自动拆分填入',
      'gw.importPlaceholder': '粘贴如 https://xxx.mypinata.cloud/ipfs/bafy...?pinataGatewayToken=...',
      'gw.importApply': '解析填入',
      'gw.nameLabel': '网关名称',
      'gw.namePlaceholder': '例如：Pinata 专属网关',
      'gw.authLabel': '鉴权协议',
      'gw.authPinata': 'Pinata Header（推荐 · x-pinata-gateway-token）',
      'gw.authBearer': 'Bearer Token（Authorization: Bearer）',
      'gw.authCustom': '自定义 HTTP Header',
      'gw.authNone': '公开网关（无需密钥）',
      'gw.authLegacy': '旧版 Query 参数（兼容模式 · 不推荐）',
      'gw.customHeaderLabel': 'Header 键名',
      'gw.urlLabel': '专属网关域名（Base URL）',
      'gw.tokenLabel': 'Gateway Token / 密钥',
      'gw.tokenUnset': '未配置密钥',
      'gw.tokenEncrypted': 'DPAPI ENCRYPTED',
      'gw.tokenPlaceholder': '输入新的网关密钥（已加密保存且无需修改请留空）',
      'gw.queryWarn': '注意：Query 参数模式会将密钥附带在 URL 中，仅在网关不支持请求头鉴权时临时调试使用。',
      'gw.workersLabel': '大文件分段并发线程数',
      'gw.speedLabel': '全局最大下载速度',
      'gw.langLabel': '界面语言 / Language',
      'gw.testBtn': '测试连通性',
      'gw.deleteBtn': '删除',
      'gw.saveBtn': '保存并加密',
      'gw.hostUnset': '尚未填写域名',

      // Statusbar & speed popover
      'status.gwTitle': '点击管理专属网关与密钥',
      'status.gwReady': '{name} · DPAPI 已加密',
      'status.gwReadyPublic': '{name} · 公开网关',
      'status.gwNeedToken': '{name} · 待填密钥',
      'status.gwUnset': '未配置专属网关',
      'status.dirTitle': '默认下载目录：{dir}（点击更改）',
      'status.speedTitle': '点击随时调节全局下载限速',
      'status.speedPrefix': '⚡ 限速：',
      'status.popTitle': '全局下载限速',
      'status.trayHint': '下载中关窗进托盘',

      // Toasts & confirms
      'toast.timeout': '操作超时（{action}），请重试',
      'toast.opFailed': '操作失败',
      'toast.initFailed': '初始化失败：{msg}',
      'toast.speedLimited': '已限制全局下载速度为 {limit}',
      'toast.speedUnlimited': '已解除全局下载限速',
      'toast.speedSaveFail': '保存限速设置失败：{msg}',
      'toast.dirUpdated': '已更新默认保存目录',
      'toast.clipboardEmpty': '剪贴板为空',
      'toast.pasteCidFirst': '请先粘贴 CID 或 IPFS 链接',
      'toast.dirEnqueued': '检测到目录，已展开为 {count} 个文件任务（共 {size}）{trunc}',
      'toast.dirTruncated': '，超出上限已截断',
      'toast.tasksAdded': '已添加 {count} 个下载任务',
      'toast.pausedCount': '已暂停 {count} 个任务（断点已保留）',
      'toast.resumedCount': '已继续 {count} 个断点任务',
      'toast.clearedDone': '已清理 {count} 条已完成任务',
      'toast.pausedOne': '已暂停，断点已保留',
      'toast.resumedOne': '已恢复断点续传',
      'toast.confirmClearHistory': '确认清空全部下载历史记录？已下载的本地文件不会被删除。',
      'toast.historyCleared': '已清空历史记录',
      'toast.diagExported': '已导出脱敏诊断包',
      'toast.diagFail': '导出诊断包失败：{msg}',
      'toast.invalidLink': '无法识别该链接，请粘贴完整的 https:// 网关链接',
      'toast.importWithToken': '已自动拆分网关域名与密钥，点「测试连通性」或「保存并加密」即可',
      'toast.importHostOnly': '已提取网关域名（链接中未检测到密钥参数）',
      'toast.workersUpdated': '已调整并发分段为 {n} 线程',
      'toast.confirmLegacyQuery': '警告：旧版 Query 参数模式会将密钥拼接在请求 URL 中，可能被网络代理或网关日志记录。\n\n仅建议在网关不支持 HTTP Header 鉴权时临时调试使用，确定要保存吗？',
      'toast.savedDpapi': '已通过 Windows DPAPI 加密保存',
      'toast.testingGateway': '正在向专属网关发送轻量探针…',
      'toast.confirmDeleteGw': '确认删除「{name}」及其已保存的加密密钥？此操作不可撤销。',
      'toast.deletedGw': '已删除该网关配置',
      'toast.gwDefaultName': '该网关',
      'toast.langSwitched': '已切换为简体中文',
      'toast.benchSelected': '已切换至最快公共网关：{name}（{ms} ms）',
      'toast.benchNone': '所有公共网关均暂不可达，请检查网络或配置私有网关',
      'err.ERR_NO_VALID_CID': '未检测到有效的 IPFS CID（支持 Qm... / bafy... / /ipfs/... / ipfs://）',
      'err.ERR_RESUME_NOT_FOUND': '未找到可续传的任务',
      'err.ERR_GATEWAY_UNCONFIGURED': '请先在「网关与安全」中配置专属网关地址',
      'err.ERR_TOKEN_MISSING': '当前网关尚未配置密钥，请先在「网关与安全」中填写',
      'err.ERR_CROSS_ORIGIN_REDIRECT': '安全拦截：网关尝试跨源重定向，已拒绝跟随以防密钥泄露',
      'err.ERR_HASH_MISMATCH': '内容完整性校验失败：下载字节与 CID 哈希不匹配，已拒绝落盘并删除临时文件',
      'err.ERR_TIMEOUT': '请求超时：网关长时间无响应，请检查网络后重试',
      'err.ERR_GATEWAY_AUTH': '网关鉴权失败（HTTP 401/403），请检查密钥是否有效或已过期',
      'err.ERR_NOT_FOUND': '网关未找到该资源（HTTP 404），请确认 CID 或路径是否正确',
      'err.ERR_RATE_LIMITED': '网关限流（HTTP 429），已自动降低并发上限，请稍后重试',
      'err.ERR_PAUSED': '已暂停（已保留断点，可继续）',
      'err.ERR_CANCELLED': '已取消下载'
    },

    en: {
      // Top bar & window controls
      'nav.downloads': 'Queue',
      'nav.history': 'History',
      'nav.gateways': 'Gateways & Vault',
      'theme.aria': 'Switch color theme',
      'theme.ikb': 'Precision Studio · IKB Blue',
      'theme.midnight': 'Obsidian · Midnight Ink',
      'theme.paper': 'Warm Paper · Ink Classic',
      'theme.orange': 'Industrial · Safety Orange',
      'lang.toggleTitle': '切换为简体中文',
      'lang.toggleText': '中文',
      'win.min': 'Minimize',
      'win.max': 'Maximize / Restore',
      'win.close': 'Close (minimizes to tray while downloading)',

      // Setup banner
      'setup.kicker': 'ACTION REQUIRED',
      'setup.title': 'No dedicated IPFS gateway configured yet',
      'setup.desc': 'Tokens are encrypted on disk via Windows DPAPI (CurrentUser) and sent only in HTTP headers — never in URLs or logs.',
      'setup.btn': 'Configure →',

      // Hero dock
      'dock.label': 'Paste CID / IPFS URL / IPNS (multi-line batch or folders supported)',
      'dock.placeholder': 'Qm... / bafy... / ipfs://... / https://.../ipfs/... (Press Enter to download)',
      'dock.spec1': 'Range Parallel',
      'dock.spec2': 'Magic Sniff',
      'dock.spec3': 'Resume',
      'dock.paste': 'Paste Clipboard',
      'dock.start': 'Download →',
      'dock.probingBtn': 'Probing…',
      'dock.detected': '{n} CID(s) detected',

      // Telemetry
      'tele.kicker': 'LIVE THROUGHPUT',
      'tele.unlimited': 'Unlimited',
      'tele.limited': 'Cap {limit}',
      'tele.activeWorkers': '{active} active · {workers}T',
      'tele.idle': 'Idle · {total} task(s)',
      'tele.idleZero': 'Idle · 0 tasks',
      'tele.gwHeader': '{name} · Header',
      'tele.gwPublic': '{name} · Public',
      'tele.gwUnset': 'No gateway set',

      // Enqueue pending
      'enqueue.title': 'Connecting to gateway & probing resource metadata…',
      'enqueue.sub': 'Automatically detects single files and nested UnixFS directories',

      // Queue toolbar
      'filter.all': 'All',
      'filter.active': 'Active',
      'filter.paused': 'Paused',
      'filter.done': 'Done',
      'filter.failed': 'Failed',
      'bulk.pauseAll': 'Pause All',
      'bulk.resumeAll': 'Resume All',
      'bulk.clearDone': 'Clear Done',

      // Empty queue
      'empty.title': 'Dock is idle — ready for IPFS CIDs',
      'empty.subHtml': 'Paste CIDs above and press <kbd>Enter</kbd> for multi-connection downloads. Folder CIDs expand automatically.',

      // Task states & actions
      'task.queued': 'QUEUED · Waiting',
      'task.probing': 'PROBING · Connecting to gateway',
      'task.receivedOnly': 'Received {received}',
      'task.committing': 'COMMITTING · Sniffing magic bytes & saving',
      'task.completed': 'Completed · {total}',
      'task.verifiedCommit': 'Saved',
      'task.pausedWithTotal': 'Paused · {received} / {total}',
      'task.pausedOnly': 'Paused · {received}',
      'task.checkpointSaved': 'Checkpoint saved',
      'task.resumableWithTotal': 'Resumable · {received} / {total}',
      'task.resumableOnly': 'Resumable · {received}',
      'task.partSaved': '.part preserved',
      'task.cancelled': 'Cancelled',
      'task.failed': 'Failed',
      'task.etaSec': '{s}s left',
      'task.etaMin': '{m}m {s}s left',
      'task.resumableTag': 'Resumable',
      'task.verifiedTag': '✓ RAW SHA-256',
      'task.verifiedTitle': 'Verified SHA-256 for single-block CIDv1 raw file (full multi-block CARv1 verification planned for v1.0)',
      'task.btnPause': 'Pause',
      'task.btnCancel': 'Cancel',
      'task.btnReveal': 'Show in Folder',
      'task.btnResume': 'Resume',
      'task.btnRetry': 'Retry',
      'task.btnRemoveTitle': 'Remove',
      'dir.summary': '{done} / {total} files completed',
      'dir.openBtn': 'Open Folder',

      // History view
      'history.title': 'Download History',
      'history.desc': 'Only sanitized CIDs and local file paths are stored — never gateway tokens',
      'history.clearBtn': 'Clear History',
      'history.emptyTitle': 'No completed downloads yet',
      'history.emptySub': 'Completed downloads will appear here for quick access to local files',

      // Gateways & Preferences view
      'gw.title': 'Gateways & Security Vault',
      'gw.desc': 'Windows DPAPI CurrentUser encryption · Header-only auth · Cross-origin redirect protection',
      'gw.exportDiag': 'Export Diagnostics',
      'gw.exportDiagTitle': 'Export scrubbed logs, settings, and version info for troubleshooting',
      'gw.benchmarkBtn': '⚡ Auto-Pick Fastest',
      'gw.benchmarkBtnBusy': 'Probing…',
      'gw.benchmarkTitle': 'Benchmark built-in public IPFS gateways in parallel and select the fastest one',
      'gw.benchmarkHeader': 'Public Gateway Latency',
      'gw.benchmarkUnreachable': 'Offline',
      'gw.benchmarkRateLimited': 'Rate Limited (429)',
      'gw.addBtn': '+ Add Gateway',
      'gw.sec1': 'Windows DPAPI CurrentUser encryption at rest',
      'gw.sec2': 'Header-based auth by default · Zero token leaks in URLs',
      'gw.sec3': 'Automatic secret scrubbing across logs & diagnostic exports',
      'gw.importKickerHtml': '✨ Only have a full link containing <code>?pinataGatewayToken=</code>?',
      'gw.importToggle': 'Auto-split from full URL',
      'gw.importPlaceholder': 'Paste e.g. https://xxx.mypinata.cloud/ipfs/bafy...?pinataGatewayToken=...',
      'gw.importApply': 'Parse & Fill',
      'gw.nameLabel': 'Gateway Name',
      'gw.namePlaceholder': 'e.g. My Pinata Gateway',
      'gw.authLabel': 'Auth Protocol',
      'gw.authPinata': 'Pinata Header (Recommended · x-pinata-gateway-token)',
      'gw.authBearer': 'Bearer Token (Authorization: Bearer)',
      'gw.authCustom': 'Custom HTTP Header',
      'gw.authNone': 'Public Gateway (No token)',
      'gw.authLegacy': 'Legacy Query Param (Compatibility · Not recommended)',
      'gw.customHeaderLabel': 'Header Name',
      'gw.urlLabel': 'Gateway Base URL',
      'gw.tokenLabel': 'Gateway Token / Secret',
      'gw.tokenUnset': 'No token set',
      'gw.tokenEncrypted': 'DPAPI ENCRYPTED',
      'gw.tokenPlaceholder': 'Enter new gateway token (leave blank to keep existing encrypted token)',
      'gw.queryWarn': 'Warning: Legacy Query mode appends the token to the request URL, which may be logged by proxies or gateways. Use only for temporary debugging.',
      'gw.workersLabel': 'Parallel Range Segments',
      'gw.speedLabel': 'Global Speed Limit',
      'gw.langLabel': 'Interface Language',
      'gw.testBtn': 'Test Connection',
      'gw.deleteBtn': 'Delete',
      'gw.saveBtn': 'Save & Encrypt',
      'gw.hostUnset': 'No URL configured',

      // Statusbar & speed popover
      'status.gwTitle': 'Manage gateways & security vault',
      'status.gwReady': '{name} · DPAPI Encrypted',
      'status.gwReadyPublic': '{name} · Public Gateway',
      'status.gwNeedToken': '{name} · Token required',
      'status.gwUnset': 'No gateway configured',
      'status.dirTitle': 'Download folder: {dir} (click to change)',
      'status.speedTitle': 'Adjust global download speed limit',
      'status.speedPrefix': '⚡ Limit: ',
      'status.popTitle': 'Global Speed Limit',
      'status.trayHint': 'Minimizes to tray while active',

      // Toasts & confirms
      'toast.timeout': 'Request timed out ({action}), please try again',
      'toast.opFailed': 'Operation failed',
      'toast.initFailed': 'Initialization failed: {msg}',
      'toast.speedLimited': 'Global speed limit set to {limit}',
      'toast.speedUnlimited': 'Global speed limit removed',
      'toast.speedSaveFail': 'Failed to save speed limit: {msg}',
      'toast.dirUpdated': 'Default download folder updated',
      'toast.clipboardEmpty': 'Clipboard is empty',
      'toast.pasteCidFirst': 'Please paste a CID or IPFS URL first',
      'toast.dirEnqueued': 'Directory detected: queued {count} files ({size}){trunc}',
      'toast.dirTruncated': ' (truncated at limit)',
      'toast.tasksAdded': 'Queued {count} download task(s)',
      'toast.pausedCount': 'Paused {count} task(s) (checkpoints preserved)',
      'toast.resumedCount': 'Resumed {count} task(s)',
      'toast.clearedDone': 'Cleared {count} completed task(s)',
      'toast.pausedOne': 'Paused — progress checkpoint preserved',
      'toast.resumedOne': 'Download resumed',
      'toast.confirmClearHistory': 'Clear all download history? Downloaded local files will not be deleted.',
      'toast.historyCleared': 'Download history cleared',
      'toast.diagExported': 'Sanitized diagnostic bundle exported',
      'toast.diagFail': 'Failed to export diagnostics: {msg}',
      'toast.invalidLink': 'Could not parse link — please paste a full https:// gateway URL',
      'toast.importWithToken': 'Split gateway host & token — click "Test Connection" or "Save & Encrypt"',
      'toast.importHostOnly': 'Extracted gateway host (no token parameter found in URL)',
      'toast.workersUpdated': 'Parallel segments set to {n} threads',
      'toast.confirmLegacyQuery': 'Warning: Legacy Query mode appends your secret to the request URL, which can be recorded by proxies or gateway logs.\n\nUse only when a gateway does not support HTTP Header auth. Save anyway?',
      'toast.savedDpapi': 'Saved & encrypted with Windows DPAPI',
      'toast.testingGateway': 'Sending lightweight probe to gateway…',
      'toast.confirmDeleteGw': 'Delete "{name}" and its encrypted token? This cannot be undone.',
      'toast.deletedGw': 'Gateway profile deleted',
      'toast.gwDefaultName': 'this gateway',
      'toast.langSwitched': 'Switched to English',
      'toast.benchSelected': 'Switched to fastest public gateway: {name} ({ms} ms)',
      'toast.benchNone': 'No public gateway responded — check your network or configure a private gateway',
      'err.ERR_NO_VALID_CID': 'No valid IPFS CID found (supports Qm... / bafy... / /ipfs/... / ipfs://)',
      'err.ERR_RESUME_NOT_FOUND': 'Resumable task not found',
      'err.ERR_GATEWAY_UNCONFIGURED': 'Please configure a gateway URL in "Gateways & Vault" first',
      'err.ERR_TOKEN_MISSING': 'Gateway token is not set. Please configure it in "Gateways & Vault"',
      'err.ERR_CROSS_ORIGIN_REDIRECT': 'Blocked: gateway attempted a cross-origin redirect (prevented token leak)',
      'err.ERR_HASH_MISMATCH': 'Integrity check failed: downloaded bytes do not match the CID hash (temp file deleted)',
      'err.ERR_TIMEOUT': 'Request timed out: gateway did not respond in time',
      'err.ERR_GATEWAY_AUTH': 'Gateway rejected credentials (HTTP 401/403). Check your token.',
      'err.ERR_NOT_FOUND': 'Content not found on gateway (HTTP 404). Verify the CID or path.',
      'err.ERR_RATE_LIMITED': 'Gateway rate limited (HTTP 429). Concurrency was automatically reduced.',
      'err.ERR_PAUSED': 'Paused (checkpoint preserved)',
      'err.ERR_CANCELLED': 'Download cancelled'
    }
  };

  function detectDefaultLang() {
    try {
      const saved = localStorage.getItem(STORAGE_KEY);
      if (VALID_LANGS.includes(saved)) return saved;
    } catch {}
    const nav = (navigator.language || 'en').toLowerCase();
    return nav.startsWith('zh') ? 'zh' : 'en';
  }

  let currentLang = detectDefaultLang();

  function getLang() {
    return currentLang;
  }

  function setLang(lang, persist = true) {
    const next = VALID_LANGS.includes(lang) ? lang : detectDefaultLang();
    currentLang = next;
    document.documentElement.lang = next === 'zh' ? 'zh-CN' : 'en';
    if (persist) {
      try { localStorage.setItem(STORAGE_KEY, next); } catch {}
    }
    applyDom();
    return next;
  }

  function t(key, params) {
    const dict = MESSAGES[currentLang] || MESSAGES.en;
    let str = dict[key] ?? MESSAGES.en[key] ?? key;
    if (params) {
      str = str.replace(/\{(\w+)\}/g, (_, k) => (params[k] !== undefined ? String(params[k]) : `{${k}}`));
    }
    return str;
  }

  function applyDom(root = document) {
    root.querySelectorAll('[data-i18n]').forEach((el) => {
      el.textContent = t(el.dataset.i18n);
    });
    root.querySelectorAll('[data-i18n-html]').forEach((el) => {
      el.innerHTML = t(el.dataset.i18nHtml);
    });
    root.querySelectorAll('[data-i18n-placeholder]').forEach((el) => {
      el.setAttribute('placeholder', t(el.dataset.i18nPlaceholder));
    });
    root.querySelectorAll('[data-i18n-title]').forEach((el) => {
      el.setAttribute('title', t(el.dataset.i18nTitle));
    });
    root.querySelectorAll('[data-i18n-aria]').forEach((el) => {
      el.setAttribute('aria-label', t(el.dataset.i18nAria));
    });

    const toggleBtn = document.getElementById('langToggleBtn');
    if (toggleBtn) {
      toggleBtn.textContent = t('lang.toggleText');
      toggleBtn.title = t('lang.toggleTitle');
    }
    document.querySelectorAll('[data-lang-set]').forEach((btn) => {
      btn.classList.toggle('active', btn.dataset.langSet === currentLang);
    });
  }

  window.CidI18n = {
    VALID_LANGS,
    MESSAGES,
    detectDefaultLang,
    getLang,
    setLang,
    t,
    applyDom
  };
})();
