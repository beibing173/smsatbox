part of 'main.dart';

extension _MobilePages on _SmsatMobileState {
  Widget _noticeLine(BuildContext context) {
    if (_notice.isEmpty) return const SizedBox.shrink();
    final colors = context.colorScheme;
    return Semantics(
      liveRegion: true,
      child: Surface(
        color: _isError ? colors.errorContainer : colors.primaryContainer,
        shape: AppShape.md,
        child: Padding(
          padding: const EdgeInsets.all(12),
          child: Text(
            _notice,
            style: TextStyle(
              fontSize: 13,
              color: _isError
                  ? colors.onErrorContainer
                  : colors.onPrimaryContainer,
            ),
          ),
        ),
      ),
    );
  }

  Widget _loginPage(BuildContext context) {
    final colors = context.colorScheme;
    return LayoutBuilder(
      builder: (context, constraints) {
        return SingleChildScrollView(
          padding: const EdgeInsets.symmetric(horizontal: 20, vertical: 24),
          child: ConstrainedBox(
            constraints: BoxConstraints(
              minHeight: (constraints.maxHeight - 48).clamp(0, double.infinity),
            ),
            child: Center(
              child: ConstrainedBox(
                constraints: const BoxConstraints(maxWidth: 460),
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.stretch,
                  spacing: 18,
                  children: [
                    Surface(
                      color: colors.primaryContainer,
                      shape: AppShape.xl,
                      child: Padding(
                        padding: const EdgeInsets.fromLTRB(20, 22, 20, 24),
                        child: Column(
                          crossAxisAlignment: CrossAxisAlignment.start,
                          spacing: 9,
                          children: [
                            GlyphIcon(
                              AppGlyphs.inbox,
                              color: colors.onPrimaryContainer,
                              size: 36,
                            ),
                            Text(
                              'SMSATBOX',
                              style: TextStyle(
                                color: colors.onPrimaryContainer,
                                fontSize: 32,
                                fontWeight: FontWeight.w800,
                                letterSpacing: -1.4,
                              ),
                            ),
                            Text(
                              '连接 SMSATBOX 服务端',
                              style: TextStyle(
                                color: colors.onPrimaryContainer,
                                fontSize: 14,
                              ),
                            ),
                          ],
                        ),
                      ),
                    ),
                    SectionCard(
                      child: Column(
                        crossAxisAlignment: CrossAxisAlignment.stretch,
                        spacing: 14,
                        children: [
                          SegmentedControl<_LoginMode>(
                            segments: const [
                              (_LoginMode.account, '账号登录'),
                              (_LoginMode.token, '访问令牌'),
                              (_LoginMode.lan, '局域网'),
                            ],
                            value: _loginMode,
                            onChanged: _changeLoginMode,
                          ),
                          Field(
                            '服务端地址',
                            _address,
                            hint: _loginMode == _LoginMode.lan
                                ? 'http://192.168.1.20:8899'
                                : 'https://sms.example.com',
                            type: TextInputType.url,
                          ),
                          Align(
                            alignment: Alignment.centerRight,
                            child: TextButton(
                              onPressed: _loggingIn || _detecting
                                  ? null
                                  : _detectServer,
                              child: Text(_detecting ? '正在检测…' : '检测服务端'),
                            ),
                          ),
                          if (_loginMode == _LoginMode.account)
                            Field('账号', _username),
                          Field(
                            switch (_loginMode) {
                              _LoginMode.account => '密码',
                              _LoginMode.token => '令牌',
                              _LoginMode.lan => '局域网口令',
                            },
                            _password,
                            hint: _loginMode == _LoginMode.lan
                                ? '服务端未设置口令时可留空'
                                : null,
                            secret: true,
                            onSubmitted: _login,
                          ),
                          if (_notice.isNotEmpty) _noticeLine(context),
                          FilledButton(
                            onPressed: _loggingIn || _detecting ? null : _login,
                            child: Text(_loggingIn ? '正在连接…' : '连接'),
                          ),
                        ],
                      ),
                    ),
                    Align(
                      alignment: Alignment.centerRight,
                      child: TextButton(
                        onPressed: _loggingIn || _detecting
                            ? null
                            : () => _selectTab(4),
                        child: const Text('外观'),
                      ),
                    ),
                  ],
                ),
              ),
            ),
          ),
        );
      },
    );
  }

  Widget _appNavigator(BuildContext context) {
    if (_loadingPrefs) {
      return Surface(
        color: context.colorScheme.surface,
        child: const Center(
          child: SizedBox(width: 112, child: LinearProgressIndicator()),
        ),
      );
    }
    return NavigatorPopHandler<void>(
      onPopWithResult: (_) => _shellNavigator.currentState?.pop(),
      child: Navigator(
        key: _shellNavigator,
        pages: [
          RootPage<void>(
            key: const ValueKey('smsatbox-root'),
            child: Builder(
              builder: (context) {
                return _api == null
                    ? Surface(
                        color: context.colorScheme.surface,
                        child: SafeArea(
                          bottom: false,
                          child: _loginPage(context),
                        ),
                      )
                    : _homePage(context);
              },
            ),
          ),
          if (_tab >= _mainTabCount) _detailRoute(_tab),
        ],
        onDidRemovePage: (page) {
          if (page is _MobileDetailPage && page.screen == _tab) {
            _selectTab(_api == null ? 0 : _mainTab);
          }
        },
      ),
    );
  }

  Page<void> _detailRoute(int index) => _MobileDetailPage(
    index,
    Builder(builder: (context) => _detailPage(context, index)),
  );

  Widget _homePage(BuildContext context) {
    final dockVisible = MediaQuery.viewInsetsOf(context).bottom == 0;
    final bottom = dockVisible
        ? NavigationDock.insetOf(context)
        : MediaQuery.paddingOf(context).bottom;
    final motion = MediaQuery.disableAnimationsOf(context)
        ? _PageMotion.off
        : _pageMotion;
    return Center(
      child: ConstrainedBox(
        constraints: const BoxConstraints(maxWidth: 730),
        child: Stack(
          fit: StackFit.expand,
          children: [
            _MobileTabDeck(
              index: _mainTab,
              motion: motion,
              pageBuilder: (context, index) =>
                  _screenFrame(context, index, bottom),
            ),
            PositionedDirectional(
              start: 0,
              end: 0,
              bottom: 0,
              child: AnimatedVisibility.bottomNavigation(
                visible: dockVisible,
                child: BarItemPresence.held(
                  child: NavigationDock(
                    selectedIndex: _mainTab,
                    onSelected: _selectTab,
                    destinations: const [
                      NavigationDockDestination(
                        glyph: AppGlyphs.inbox,
                        label: '消息',
                      ),
                      NavigationDockDestination(
                        glyph: AppGlyphs.sim,
                        label: '设备',
                      ),
                      NavigationDockDestination(
                        glyph: AppGlyphs.settings,
                        label: '设置',
                      ),
                    ],
                  ),
                ),
              ),
            ),
          ],
        ),
      ),
    );
  }

  Widget _detailPage(BuildContext context, int index) => Center(
    child: ConstrainedBox(
      constraints: const BoxConstraints(maxWidth: 730),
      child: _screenFrame(context, index, MediaQuery.paddingOf(context).bottom),
    ),
  );

  Widget _screenFrame(BuildContext context, int index, double bottom) {
    const titles = ['消息', '设备', '设置', 'eSIM 管理', '外观', '关于'];
    final busy = _loading || _working;
    return MobileScaffold(
      title: titles[index],
      loading: index == _aboutTab ? _checkingUpdate : busy && index == _tab,
      onBack: index >= _mainTabCount
          ? () => Navigator.of(context).maybePop()
          : null,
      actions: [
        if (index == 0 || index == 1 || index == 3)
          AppBarActionButton(
            data: IconButtonData(
              glyph: AppGlyphs.refresh,
              tooltip: '刷新',
              onPressed: busy ? null : () => _load(),
            ),
          ),
        if (index == 0)
          FilledButton(
            onPressed: _working ? null : () => _compose(context),
            child: const Text('写短信'),
          ),
      ],
      body: (context) => switch (index) {
        0 => _messagePage(context, bottom),
        1 => _devicePage(context, bottom),
        2 => _settingsPage(context, bottom),
        3 => _esimPage(context, bottom),
        4 => _appearancePage(context, bottom),
        _ => _aboutPage(context),
      },
    );
  }

  List<Widget> _pageNotices(BuildContext context, int index) => [
    if (index == _tab && _notice.isNotEmpty)
      Padding(
        padding: const EdgeInsets.only(bottom: 12),
        child: _noticeLine(context),
      ),
  ];

  Widget _messagePage(BuildContext context, double bottom) => ListView.builder(
    key: const PageStorageKey('messages'),
    padding: context.listInsets.page(
      top: context.contentTopPadding,
      bottom: 8 + bottom,
    ),
    itemCount: _messages.length + 2,
    itemBuilder: (context, index) {
      if (index == 0) {
        return Padding(
          padding: const EdgeInsets.only(bottom: 15),
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.stretch,
            spacing: 14,
            children: [
              if (_tab == 0 && _notice.isNotEmpty) _noticeLine(context),
              _messageStats(context),
              SearchField(
                controller: _search,
                hintText: '搜索号码、短信正文',
                onChanged: (_) {
                  _searchDelay?.cancel();
                  _searchDelay = Timer(
                    const Duration(milliseconds: 350),
                    () => unawaited(_load()),
                  );
                },
                onSubmitted: () {
                  _searchDelay?.cancel();
                  unawaited(_load());
                },
              ),
              SegmentedControl<String>(
                segments: const [('', '全部'), ('sms', '短信'), ('call', '来电')],
                value: _filter,
                onChanged: (value) {
                  _update(() => _filter = value);
                  unawaited(_load());
                },
              ),
              Wrap(
                spacing: 7,
                runSpacing: 4,
                crossAxisAlignment: WrapCrossAlignment.center,
                children: [
                  if (_api?.isLan != true)
                    OutlinedButton(
                      onPressed: _working ? null : () => _filterSlot(context),
                      child: Text(_slotFilter == null ? '全部卡槽' : '卡槽筛选已开启'),
                    ),
                  TextButton(
                    onPressed: _working || (_stats['unread'] ?? 0) == 0
                        ? null
                        : () => _markAll(context),
                    child: const Text('全部已读'),
                  ),
                ],
              ),
            ],
          ),
        );
      }
      if (index == _messages.length + 1) {
        if (_messages.isEmpty) {
          return Center(
            child: Padding(
              padding: const EdgeInsets.all(24),
              child: muted(context, _loading ? '正在加载消息…' : '没有符合条件的消息'),
            ),
          );
        }
        return _messages.length < _messageTotal
            ? Center(
                child: TextButton(
                  onPressed: _loading ? null : () => _load(more: true),
                  child: const Text('加载更多'),
                ),
              )
            : const SizedBox(height: 8);
      }
      return _messageCard(context, _messages[index - 1]);
    },
  );

  Widget _messageStats(BuildContext context) {
    final colors = context.colorScheme;
    final stats = [
      ('总消息', _stats['total']),
      ('未读', _stats['unread']),
      ('今日', _stats['today']),
      ('验证码', _stats['codes']),
    ];
    return Surface(
      color: colors.primaryContainer,
      shape: AppShape.lg,
      child: Padding(
        padding: const EdgeInsets.symmetric(horizontal: 13, vertical: 14),
        child: Row(
          children: [
            for (final (title, value) in stats)
              Expanded(
                child: Column(
                  spacing: 3,
                  children: [
                    Text(
                      label(value),
                      maxLines: 1,
                      overflow: TextOverflow.ellipsis,
                      style: TextStyle(
                        color: colors.onPrimaryContainer,
                        fontSize: 22,
                        fontWeight: FontWeight.w800,
                      ),
                    ),
                    Text(
                      title,
                      style: TextStyle(
                        color: colors.onPrimaryContainer,
                        fontSize: 11,
                      ),
                    ),
                  ],
                ),
              ),
          ],
        ),
      ),
    );
  }

  Widget _messageCard(BuildContext context, Json message) {
    final colors = context.colorScheme;
    final isRead = message['is_read'] == true;
    final kind = message['kind'] == 'call' ? '来电' : '短信';
    final sender = label(message['sender'], '未知号码');
    final code = label(message['code'], '');
    final meta = [
      if (message['device_name'] != null) label(message['device_name'], ''),
      if (message['slot_index'] != null) "卡槽 ${message['slot_index']}",
    ].where((value) => value.isNotEmpty).join(' · ');
    return Padding(
      padding: const EdgeInsets.only(bottom: 8),
      child: Card(
        radius: 17,
        fill: colors.surfaceContainerLow,
        onPressed: () => _showMessage(context, message),
        padding: const EdgeInsets.fromLTRB(13, 13, 12, 12),
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.stretch,
          spacing: 6,
          children: [
            Row(
              spacing: 8,
              children: [
                GlyphIcon(
                  kind == '来电' ? AppGlyphs.call : AppGlyphs.inbox,
                  size: 19,
                  color: colors.primary,
                ),
                Expanded(
                  child: Text(
                    sender,
                    maxLines: 1,
                    overflow: TextOverflow.ellipsis,
                    style: const TextStyle(
                      fontWeight: FontWeight.w700,
                      fontSize: 16,
                    ),
                  ),
                ),
                Tag(isRead ? kind : '未读 · $kind', highlight: !isRead),
              ],
            ),
            Text(
              label(message['content'], '无正文'),
              maxLines: 2,
              overflow: TextOverflow.ellipsis,
            ),
            Wrap(
              spacing: 7,
              runSpacing: 3,
              crossAxisAlignment: WrapCrossAlignment.center,
              children: [
                muted(
                  context,
                  [
                    displayTime(message['received_at']),
                    if (meta.isNotEmpty) meta,
                  ].join(' · '),
                ),
                if (code.isNotEmpty)
                  TextButton(
                    onPressed: () => _copy(code, '验证码已复制'),
                    child: Text('复制 $code'),
                  ),
              ],
            ),
          ],
        ),
      ),
    );
  }

  Future<void> _copy(String text, String feedback) async {
    try {
      await Clipboard.setData(ClipboardData(text: text));
      if (mounted) _feedback(feedback);
    } catch (error) {
      if (mounted) _feedback(friendlyError(error), error: true);
    }
  }

  Future<void> _showMessage(BuildContext context, Json message) async {
    final content = label(message['content'], '无正文');
    final id = message['id'];
    final markRead = message['is_read'] != true && id is int;
    final dialog = showFloatingDialog<void>(
      context: context,
      child: Builder(
        builder: (context) => AlertDialog(
          title: label(message['sender'], '未知号码'),
          child: ConstrainedBox(
            constraints: BoxConstraints(
              maxHeight: MediaQuery.sizeOf(context).height * .42,
            ),
            child: SingleChildScrollView(
              child: SelectableText(
                "${displayTime(message['received_at'])}\n\n$content",
              ),
            ),
          ),
          actions: [
            TextButton(
              onPressed: () => _copy(content, '正文已复制'),
              child: const Text('复制正文'),
            ),
            TextButton(
              onPressed: () => Navigator.pop(context),
              child: const Text('关闭'),
            ),
          ],
        ),
      ),
    );
    if (markRead) {
      unawaited(
        _perform((api) async {
          await api.markRead(id);
          return '';
        }),
      );
    }
    await dialog;
  }

  Future<void> _markAll(BuildContext context) async {
    if (!await confirm(context, '全部标为已读', '当前账号可访问的消息将全部标为已读。')) return;
    await _perform((api) async {
      final result = await api.markAllRead();
      return result['updated'] == null
          ? '已全部标为已读'
          : "已标记 ${result['updated']} 条消息";
    });
  }

  Future<List<Json>> _fetchDevices() async {
    final api = _api;
    if (api == null) return [];
    try {
      final devices = await api.devices();
      return mounted && _api == api ? devices : [];
    } catch (error) {
      if (mounted) _feedback(friendlyError(error), error: true);
      return [];
    }
  }

  Future<void> _filterSlot(BuildContext context) async {
    final devices = await _fetchDevices();
    if (!context.mounted) return;
    final selection = await _pick(context, '按卡槽筛选', [
      (0, '全部卡槽'),
      for (final device in devices)
        for (final slot in rows(device['slots']))
          if (slot['id'] is int)
            (
              slot['id'] as int,
              "${label(device['device_name'])} · ${_slotName(slot)}",
            ),
    ]);
    if (selection == null || !mounted) return;
    _update(() => _slotFilter = selection == 0 ? null : selection);
    await _load();
  }

  Future<void> _compose(BuildContext context) async {
    int? slot;
    if (_api?.isLan != true) {
      final devices = await _fetchDevices();
      if (!context.mounted) return;
      final options = [
        for (final device in devices)
          for (final item in rows(device['slots']))
            if (device['online'] == true &&
                item['id'] is int &&
                item['is_active'] != false)
              (
                item['id'] as int,
                "${label(device['device_name'])} · ${_slotName(item)}",
              ),
      ];
      if (options.isEmpty) {
        _feedback('没有可用的在线卡槽', error: true);
        return;
      }
      slot = await _pick(context, '选择发信卡槽', options);
      if (slot == null || !context.mounted) return;
    }
    final values = await editFields(context, '写短信', [
      field('number', '收件号码'),
      field('content', '短信正文', lines: 5),
    ], action: '发送');
    if (values == null) return;
    await _perform((api) async {
      await api.sendSms(values['number']!, values['content']!, slot: slot);
      return api.isLan ? '短信已发送' : '发送任务已提交';
    });
  }

  Future<int?> _pick(
    BuildContext context,
    String title,
    List<(int, String)> choices,
  ) => showFloatingDialog<int>(
    context: context,
    child: Builder(
      builder: (context) => AlertDialog(
        title: title,
        child: ConstrainedBox(
          constraints: BoxConstraints(
            maxHeight: MediaQuery.sizeOf(context).height * .48,
          ),
          child: SingleChildScrollView(
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.stretch,
              children: [
                for (final (id, text) in choices)
                  TextButton(
                    onPressed: () => Navigator.pop(context, id),
                    child: Text(text),
                  ),
              ],
            ),
          ),
        ),
        actions: [
          TextButton(
            onPressed: () => Navigator.pop(context),
            child: const Text('取消'),
          ),
        ],
      ),
    ),
  );

  String _slotName(Json slot) => label(
    slot['remark'],
    label(slot['phone_number'], "卡槽 ${label(slot['slot_index'])}"),
  );

  Widget _devicePage(BuildContext context, double bottom) => ListView(
    key: const PageStorageKey('devices'),
    padding: context.listInsets.page(
      top: context.contentTopPadding,
      bottom: 12 + bottom,
    ),
    children: [
      ..._pageNotices(context, 1),
      if (_devices.isEmpty)
        SectionCard(child: muted(context, _loading ? '正在加载设备…' : '当前账号下没有设备')),
      for (final device in _devices)
        Padding(
          padding: const EdgeInsets.only(bottom: 12),
          child: SectionCard(
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.stretch,
              spacing: 9,
              children: [
                Row(
                  spacing: 8,
                  children: [
                    Expanded(
                      child: heading(label(device['device_name'], '未命名设备')),
                    ),
                    Tag(
                      device['online'] == true ? '在线' : '离线',
                      highlight: device['online'] == true,
                    ),
                  ],
                ),
                if (label(device['remark'], '').isNotEmpty)
                  Text(label(device['remark'])),
                muted(
                  context,
                  [
                    if (device['model'] != null) label(device['model']),
                    if (device['firmware_version'] != null)
                      '固件 ${device['firmware_version']}',
                    label(device['local_ip']),
                  ].join(' · '),
                ),
                if (_api?.isLan == true)
                  muted(
                    context,
                    [
                      label(device['carrier'], '未知运营商'),
                      if (device['signal_dbm'] case final num signal
                          when signal < 0)
                        '$signal dBm',
                      if (device['sim_state'] != null)
                        label(device['sim_state']),
                    ].join(' · '),
                  ),
                if (device['last_seen_at'] != null)
                  muted(context, "最后上线 ${displayTime(device['last_seen_at'])}"),
                for (final slot in rows(device['slots']))
                  _slotCard(context, slot),
              ],
            ),
          ),
        ),
    ],
  );

  Widget _slotCard(BuildContext context, Json slot) {
    final module = slot['module'] as Json? ?? {};
    final signal = module['signal_dbm'] ?? slot['signal_dbm'];
    return Card(
      radius: 14,
      fill: context.colorScheme.surfaceContainer,
      padding: const EdgeInsets.symmetric(vertical: 9),
      onPressed: _working ? null : () => _editSlot(context, slot),
      child: ListRow(
        leading: const GlyphIcon(AppGlyphs.sim, size: 22),
        title: Text(
          _slotName(slot),
          style: const TextStyle(fontWeight: FontWeight.w700),
        ),
        subtitle: Text(
          [
            label(module['carrier'], label(slot['carrier'], '未知运营商')),
            if (signal is num && signal < 0) '$signal dBm',
            if (label(module['reg_text'], '').isNotEmpty)
              label(module['reg_text']),
            if (slot['is_active'] == false || slot['visible'] == false) '已隐藏',
          ].join(' · '),
        ),
        trailing: const GlyphIcon(Glyphs.chevronForward, size: 15),
      ),
    );
  }

  Future<void> _editSlot(BuildContext context, Json slot) async {
    final visible = (slot['visible'] ?? slot['is_active']) != false;
    final choice = await _pick(context, _slotName(slot), [
      (1, '编辑卡槽资料'),
      (2, visible ? '隐藏卡槽' : '显示卡槽'),
    ]);
    if (choice == null || !context.mounted) return;
    final Json? update = choice == 2
        ? {'is_active': !visible}
        : await editFields(context, '编辑卡槽', [
            field('remark', '备注', value: label(slot['remark'], '')),
            field('phone_number', '号码', value: label(slot['phone_number'], '')),
            field('carrier', '运营商', value: label(slot['carrier'], '')),
            field('plan_name', '套餐名称', value: label(slot['plan_name'], '')),
          ]);
    if (update == null) return;
    await _perform((api) async {
      await api.request('PATCH', "/devices/slots/${slot['id']}", body: update);
      return '卡槽资料已保存';
    });
  }

  Widget _settingsPage(BuildContext context, double bottom) => ListView(
    key: const PageStorageKey('settings'),
    padding: context.listInsets.page(
      top: context.contentTopPadding,
      bottom: 16 + bottom,
    ),
    children: [
      ..._pageNotices(context, 2),
      generateSection(
        title: '连接',
        items: [
          DecorationListItem(
            title: const Text('服务端'),
            subtitle: SelectableText(_address.text.trim()),
          ),
          DecorationListItem(
            title: Text(_api?.isLan == true ? '局域网设备' : '账号'),
            subtitle: Text(label(_user)),
          ),
          DecorationListItem(
            title: Text(
              '退出登录',
              style: TextStyle(color: context.colorScheme.error),
            ),
            onPressed: () => _confirmLogout(context),
          ),
        ],
      ),
      generateSection(
        title: '偏好',
        items: [
          DecorationListItem(
            leading: const GlyphIcon(AppGlyphs.settings),
            title: const Text('外观'),
            trailing: const GlyphIcon(Glyphs.chevronForward, size: 16),
            onPressed: () => _selectTab(4),
          ),
          if (_api?.isLan != true)
            DecorationListItem(
              leading: const GlyphIcon(AppGlyphs.inbox),
              title: const Text('新消息通知'),
              trailing: Switch(
                value: _notifications,
                onChanged: _setNotifications,
              ),
              onPressed: () => _setNotifications(!_notifications),
            ),
        ],
      ),
      generateSection(
        title: '工具',
        items: [
          if (_api?.isLan != true)
            DecorationListItem(
              leading: const GlyphIcon(AppGlyphs.sim),
              title: const Text('eSIM 管理'),
              trailing: const GlyphIcon(Glyphs.chevronForward, size: 16),
              onPressed: () => _selectTab(3),
            ),
          DecorationListItem(
            leading: const GlyphIcon(_aboutInfoGlyph),
            title: const Text('关于'),
            subtitle: _availableRelease == null
                ? null
                : Text('可用更新 ${_availableRelease!.tag}'),
            trailing: const GlyphIcon(Glyphs.chevronForward, size: 16),
            onPressed: () => _selectTab(_aboutTab),
          ),
        ],
      ),
    ],
  );

  void _setNotifications(bool value) {
    _update(() => _notifications = value);
    unawaited(
      _savePreference({'notify_enabled': value}, requestPermission: value),
    );
  }

  Future<void> _savePreference(
    Json values, {
    bool requestPermission = false,
  }) async {
    try {
      await _store(values);
      if (requestPermission)
        await mobilePlatform.invokeMethod<void>('notificationPermission');
    } catch (error) {
      if (mounted) _feedback(friendlyError(error), error: true);
    }
  }

  Future<void> _confirmLogout(BuildContext context) async {
    if (await confirm(context, '退出登录', '退出后需要重新验证账号。', action: '退出')) {
      await _logout();
    }
  }
}
