part of 'main.dart';

extension _DesktopViews on _SmsatDesktopState {
  Widget _body(List<Widget> children) => Align(
    alignment: Alignment.topCenter,
    child: ConstrainedBox(
      constraints: const BoxConstraints(maxWidth: 1120),
      child: ListView(
        key: PageStorageKey(_page.name),
        padding: const EdgeInsets.fromLTRB(24, 8, 24, 28),
        children: children,
      ),
    ),
  );

  List<Json> _filtered(List<String> keys) {
    final query = _search.text.trim().toLowerCase();
    return [
      for (final row in _rows[_page] ?? const <Json>[])
        if (query.isEmpty ||
            keys.any(
              (key) => textValue(row[key], '').toLowerCase().contains(query),
            ))
          row,
    ];
  }

  Widget _searchBox(String hint) => SizedBox(
    width: 285,
    child: FilledInputTheme(
      child: TextField(
        controller: _search,
        decoration: InputDecoration(hintText: hint),
        onChanged: (_) => _redraw(),
      ),
    ),
  );

  void _redraw() => _change(() {});

  Widget _messages(BuildContext context) {
    final stats = object(_snapshot['stats']);
    final rows = _filtered(['number', 'contactName', 'content', 'code']);
    return _body([
      Wrap(
        spacing: 12,
        runSpacing: 12,
        children: [
          for (final (label, value) in [
            ('全部消息', stats['total']),
            ('未读', stats['unread']),
            ('今日短信', stats['todaySms']),
            ('未接来电', stats['missedCall']),
          ])
            SizedBox(
              width: 142,
              child: _CardContent(
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  spacing: 8,
                  children: [
                    Text(label, style: AppTextStyle.caption1.of(context)),
                    Text(
                      textValue(value, '0'),
                      style: AppTextStyle.title2.of(context, emphasized: true),
                    ),
                  ],
                ),
              ),
            ),
        ],
      ),
      const SizedBox(height: 16),
      Wrap(
        spacing: 10,
        runSpacing: 10,
        crossAxisAlignment: WrapCrossAlignment.center,
        children: [
          _searchBox('搜索号码、短信或验证码'),
          TonalButton(
            label: '全部标为已读',
            onPressed: _busy || rows.isEmpty
                ? null
                : () => _run('markAllRead', success: '已全部标为已读'),
          ),
        ],
      ),
      generateSection(
        title: '消息记录',
        items: rows.isEmpty
            ? [
                DecorationListItem(
                  title: Text(_search.text.trim().isEmpty ? '暂无消息' : '没有匹配的消息'),
                ),
              ]
            : [
                for (final row in rows)
                  DecorationListItem(
                    title: Text(_sender(row)),
                    subtitle: Text(
                      textValue(row['content'], '无正文'),
                      maxLines: 2,
                      overflow: TextOverflow.ellipsis,
                    ),
                    leading: const GlyphIcon(_messageGlyph),
                    trailing: row['isRead'] == false
                        ? const _Pill('未读', active: true)
                        : Text(
                            _dateLabel(row['occurredAt']),
                            style: AppTextStyle.caption1.of(context),
                          ),
                    onPressed: () => _messageDetail(context, row),
                  ),
              ],
      ),
    ]);
  }

  Future<void> _messageDetail(BuildContext context, Json row) async {
    final code = textValue(row['code'], '');
    var reply = false;
    await showFloatingDialog<void>(
      context: context,
      child: Builder(
        builder: (dialogContext) => AlertDialog(
          title: _sender(row),
          child: Column(
            mainAxisSize: MainAxisSize.min,
            crossAxisAlignment: CrossAxisAlignment.start,
            spacing: 12,
            children: [
              Text(_dateLabel(row['occurredAt'])),
              SelectableText(textValue(row['content'], '无正文')),
              if (code.isNotEmpty) SelectableText('验证码 $code'),
            ],
          ),
          actions: [
            if (row['number'] is String && (row['number'] as String).isNotEmpty)
              TextButton(
                onPressed: () {
                  reply = true;
                  Navigator.pop(dialogContext);
                },
                child: const Text('回复'),
              ),
            if (code.isNotEmpty)
              TextButton(
                onPressed: () => Clipboard.setData(ClipboardData(text: code)),
                child: const Text('复制验证码'),
              ),
            TextButton(
              onPressed: () => Navigator.pop(dialogContext),
              child: const Text('关闭'),
            ),
          ],
        ),
      ),
    );
    if (row['isRead'] == false && mounted) {
      await _run('markRead', payload: {'id': row['id']});
    }
    if (reply && context.mounted)
      await _compose(context, textValue(row['number'], ''));
  }

  Future<void> _compose(BuildContext context, [String number = '']) async {
    final sent = await showFloatingDialog<bool>(
      context: context,
      child: _Editor(
        title: '写短信',
        action: '发送',
        fields: [
          _field('number', '收件号码', number),
          _field('message', '短信内容', '', false, 5),
        ],
        save: (payload) async => widget.request('send', payload),
      ),
    );
    if (sent == true && mounted) {
      _feedback('短信已发送');
      await _refresh();
    }
  }

  Widget _calls(BuildContext context) {
    final rows = _filtered(['number', 'contactName', 'content']);
    return _body([
      Wrap(
        spacing: 12,
        runSpacing: 12,
        crossAxisAlignment: WrapCrossAlignment.center,
        children: [
          _searchBox('搜索来电'),
          SegmentedControl<bool>(
            segments: const [(false, '全部'), (true, '仅未接')],
            value: _missed,
            onChanged: (value) {
              _change(() => _missed = value);
              unawaited(_refresh());
            },
          ),
          TonalButton(
            label: '清空通话记录',
            onPressed: _busy || rows.isEmpty
                ? null
                : () async {
                    if (await _confirm(
                          context,
                          '清空通话记录',
                          '全部通话记录将被删除。',
                          '清空',
                        ) &&
                        mounted) {
                      await _run('clearCalls', success: '通话记录已清空');
                    }
                  },
          ),
          if (_snapshot['online'] == true)
            TonalButton(
              label: '挂断',
              onPressed: _busy ? null : () => _run('hangUp', success: '已挂断'),
            ),
        ],
      ),
      generateSection(
        title: '通话记录',
        items: rows.isEmpty
            ? const [DecorationListItem(title: Text('暂无通话记录'))]
            : [
                for (final row in rows)
                  DecorationListItem(
                    leading: const GlyphIcon(_phoneGlyph),
                    title: Text(_sender(row)),
                    subtitle: Text(
                      '${textValue(row['content'], '来电')}  ·  ${_dateLabel(row['occurredAt'])}',
                    ),
                    trailing: TonalButton(
                      label: '回拨',
                      onPressed: _busy || _snapshot['online'] != true
                          ? null
                          : () => _dial(context, row),
                    ),
                  ),
              ],
      ),
    ]);
  }

  Future<void> _dial(BuildContext context, Json row) async {
    final number = textValue(row['number'], '');
    final call = await showFloatingDialog<bool>(
      context: context,
      child: Builder(
        builder: (context) => AlertDialog(
          title: '回拨',
          child: Text(number),
          actions: [
            TextButton(
              onPressed: () => Navigator.pop(context),
              child: const Text('取消'),
            ),
            TextButton(
              onPressed: () => Navigator.pop(context, true),
              child: const Text('拨打'),
            ),
          ],
        ),
      ),
    );
    if (call == true && mounted)
      await _run('dial', payload: {'number': number}, success: '正在拨打');
  }

  Widget _contacts(BuildContext context) {
    final rows = _filtered(['number', 'name', 'group']);
    return _body([
      Align(alignment: Alignment.centerLeft, child: _searchBox('搜索联系人')),
      generateSection(
        title: '联系人',
        items: rows.isEmpty
            ? const [DecorationListItem(title: Text('暂无联系人'))]
            : [
                for (final person in rows)
                  DecorationListItem(
                    leading: const GlyphIcon(_contactGlyph),
                    title: Text(textValue(person['name'])),
                    subtitle: Text(
                      '${textValue(person['number'])}  ·  ${textValue(person['group'], '未分组')}',
                    ),
                  ),
              ],
      ),
    ]);
  }

  Widget _devices(BuildContext context) {
    final device = object(_snapshot['device']);
    final online = _snapshot['online'] == true;
    return _body([
      Wrap(
        spacing: 8,
        runSpacing: 8,
        children: [
          TonalButton(
            label: online ? '读取模组状态' : '连接模组',
            onPressed: _busy
                ? null
                : () => _run(online ? 'refreshDevice' : 'connect'),
          ),
          TonalButton(
            label: '扫描网络',
            onPressed: _busy || !online ? null : () => _scan(context),
          ),
          TonalButton(
            label: '修复语音',
            onPressed: _busy || !online
                ? null
                : () async {
                    final result = await _run('recoverVoice');
                    if (result == false && mounted)
                      _feedback('语音仍不可用', error: true);
                    if (result == true && mounted) _feedback('语音已启用');
                  },
          ),
        ],
      ),
      generateSection(
        title: '模组信息',
        items: [
          _valueRow('连接状态', _snapshot['status']),
          if (device.isNotEmpty) ...[
            _valueRow('型号', device['model']),
            _valueRow('串口', device['portName']),
            _valueRow('固件版本', device['firmware']),
            _valueRow('IMEI', device['imei']),
          ],
        ],
      ),
      for (final slot in objects(device['slots']))
        generateSection(
          title: textValue(slot['name'], 'SIM 卡'),
          items: [
            _valueRow('运营商', slot['carrier']),
            _valueRow('号码', slot['phoneNumber']),
            _valueRow('信号', '${textValue(slot['dbm'])} dBm'),
            _valueRow('注册状态', slot['registrationText']),
            _valueRow('ICCID', slot['iccid']),
            _valueRow('IMSI', slot['imsi']),
          ],
        ),
    ]);
  }

  Future<void> _scan(BuildContext context) async {
    final result = object(await _run('scan', refresh: false));
    if (result.isEmpty || !context.mounted) return;
    final networks = objects(result['networks']);
    await showFloatingDialog<void>(
      context: context,
      child: Builder(
        builder: (context) => AlertDialog(
          title: '网络扫描',
          child: Text(
            networks.isEmpty
                ? '没有发现可用网络'
                : [
                    for (final network in networks)
                      '${textValue(network['plmn'])}  ${textValue(network['carrierName'])}  ${textValue(network['statusText'])}',
                  ].join('\n'),
          ),
          actions: [
            TextButton(
              onPressed: () => Navigator.pop(context),
              child: const Text('关闭'),
            ),
          ],
        ),
      ),
    );
  }

  Widget _esimView(BuildContext context) => _body([
    Align(
      alignment: Alignment.centerLeft,
      child: TonalButton(
        label: '检测 eSIM',
        onPressed: _busy
            ? null
            : () async {
                final response = await _run('esim', refresh: false);
                if (response is Json && mounted)
                  _change(() => _esim = response);
              },
      ),
    ),
    generateSection(
      title: 'eUICC 信息',
      items: [
        _valueRow('检测结果', textValue(_esim['message'], '连接模组后可检测 eSIM')),
        if (_esim['eid'] != null) _valueRow('EID', _esim['eid']),
      ],
    ),
    if (objects(_esim['profiles']).isNotEmpty)
      generateSection(
        title: 'Profile 列表',
        items: [
          for (final profile in objects(_esim['profiles']))
            DecorationListItem(
              title: Text(
                textValue(
                  profile['name'],
                  textValue(profile['provider'], 'eSIM'),
                ),
              ),
              subtitle: Text(textValue(profile['iccid'])),
              trailing: _Pill(
                profile['enabled'] == true ? '已启用' : '未启用',
                active: profile['enabled'] == true,
              ),
            ),
        ],
      ),
  ]);
}

String _sender(Json row) =>
    textValue(row['contactName'], textValue(row['number'], '系统消息'));

String _dateLabel(Object? value) {
  final date = value is String ? DateTime.tryParse(value)?.toLocal() : null;
  if (date == null) return '—';
  String two(int number) => number.toString().padLeft(2, '0');
  return '${two(date.month)}-${two(date.day)}  ${two(date.hour)}:${two(date.minute)}';
}
