part of 'main.dart';

extension _MobileEsim on _SmsatMobileState {
  Widget _esimPage(BuildContext context, double bottom) => ListView(
    key: const PageStorageKey('esim'),
    padding: context.listInsets.page(
      top: context.appBarInset,
      bottom: 16 + bottom,
    ),
    children: [
      ..._pageNotices(context, 3),
      if (_esim.isEmpty)
        SectionCard(
          child: muted(context, _loading ? '正在加载 eSIM…' : '没有可见的 eUICC 卡'),
        ),
      for (final card in _esim)
        Padding(
          padding: const EdgeInsets.only(bottom: 12),
          child: SectionCard(child: _esimCard(context, card)),
        ),
      if (_downloadTask case final task?)
        Padding(
          padding: const EdgeInsets.only(bottom: 12),
          child: SectionCard(
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              spacing: 8,
              children: [
                heading("下载任务 #${task['id']}"),
                Text(label(task['message'] ?? task['state'])),
                if (task['error'] != null) muted(context, label(task['error'])),
                if (task['progress'] is num)
                  LinearProgressIndicator(
                    value: ((task['progress'] as num) / 100).clamp(0, 1),
                  ),
                TextButton(
                  onPressed: _working ? null : () => _checkDownload(task['id']),
                  child: const Text('刷新下载状态'),
                ),
              ],
            ),
          ),
        ),
      if (_history.isNotEmpty)
        SectionCard(
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.stretch,
            spacing: 8,
            children: [
              heading('最近指令'),
              for (final item in _history)
                ListRow(
                  title: Text(_operation(item['operation'])),
                  subtitle: Text(displayTime(item['created_at'])),
                  trailing: Tag(_commandState(item['status'])),
                ),
            ],
          ),
        ),
    ],
  );

  Widget _esimCard(BuildContext context, Json card) => Column(
    crossAxisAlignment: CrossAxisAlignment.stretch,
    spacing: 10,
    children: [
      Row(
        spacing: 8,
        children: [
          Expanded(
            child: heading(
              "${label(card['device_name'], 'eUICC')} · 卡槽 ${label(card['slot_index'])}",
            ),
          ),
          Tag(
            card['online'] == true ? '在线' : '离线',
            highlight: card['online'] == true,
          ),
        ],
      ),
      SelectableText("EID  ${label(card['eid'])}"),
      muted(context, "已安装 ${label(card['installed_apps'], '0')} 个配置"),
      ListRow(
        title: const Text('启用 eSIM 管理'),
        trailing: Switch(
          value: card['user_enabled'] == true,
          onChanged: _working ? null : (value) => _toggleEsim(card, value),
        ),
      ),
      Wrap(
        spacing: 8,
        runSpacing: 6,
        children: [
          OutlinedButton(
            onPressed: _working ? null : () => _esimCommand(card, 'refresh'),
            child: const Text('读取卡片'),
          ),
          FilledButton(
            onPressed: _working ? null : () => _downloadEsim(context, card),
            child: const Text('下载配置'),
          ),
        ],
      ),
      for (final profile in rows(card['profiles']))
        Card(
          radius: 13,
          fill: context.colorScheme.surfaceContainer,
          onPressed: _working
              ? null
              : () => _editProfile(context, card, profile),
          padding: const EdgeInsets.symmetric(vertical: 8),
          child: ListRow(
            title: Text(_profileName(profile)),
            subtitle: Text(label(profile['iccid'])),
            trailing: Tag(
              profile['state'] == 1 ? '使用中' : '未启用',
              highlight: profile['state'] == 1,
            ),
          ),
        ),
    ],
  );

  String _profileName(Json profile) => label(
    profile['nickname'],
    label(profile['profile_name'], label(profile['provider'], '未命名配置')),
  );

  String _operation(Object? operation) => switch (operation) {
    'refresh' => '读取卡片',
    'enable' => '启用配置',
    'disable' => '停用配置',
    'delete' => '删除配置',
    'nickname' => '修改昵称',
    _ => label(operation),
  };

  String _commandState(Object? state) => switch (state) {
    'pending' => '待执行',
    'sent' => '已下发',
    'done' => '完成',
    'failed' => '失败',
    _ => label(state),
  };

  Future<void> _toggleEsim(Json card, bool enabled) => _perform((api) async {
    await api.request(
      'PATCH',
      "/esim/${card['id']}/toggle",
      body: {'user_enabled': enabled},
    );
    return enabled ? 'eSIM 管理已启用' : 'eSIM 管理已关闭';
  });

  Future<void> _esimCommand(
    Json card,
    String operation, {
    Json? profile,
    String nickname = '',
  }) => _perform((api) async {
    await api.request(
      'POST',
      '/esim/command',
      body: {
        'device_id': card['device_id'],
        'slot_index': card['slot_index'],
        'operation': operation,
        'iccid': profile?['iccid'] ?? '',
        'nickname': nickname,
      },
    );
    return '指令已提交，等待设备执行';
  });

  Future<void> _editProfile(
    BuildContext context,
    Json card,
    Json profile,
  ) async {
    final active = profile['state'] == 1;
    final choice = await _pick(context, _profileName(profile), [
      (1, '修改昵称'),
      (2, active ? '停用配置' : '启用配置'),
      (3, '删除配置'),
    ]);
    if (choice == null || !context.mounted) return;
    if (choice == 1) {
      final values = await editFields(context, '修改昵称', [
        field('nickname', '昵称', value: label(profile['nickname'], '')),
      ]);
      if (values != null) {
        await _esimCommand(
          card,
          'nickname',
          profile: profile,
          nickname: values['nickname']!,
        );
      }
    } else if (choice == 2) {
      await _esimCommand(card, active ? 'disable' : 'enable', profile: profile);
    } else if (await confirm(
      context,
      '删除 eSIM 配置',
      '此操作会删除卡内配置，确定继续？',
      action: '删除',
      destructive: true,
    )) {
      await _esimCommand(card, 'delete', profile: profile);
    }
  }

  Future<void> _downloadEsim(BuildContext context, Json card) async {
    final entry = await _pick(context, '获取 eSIM 激活码', [
      (1, '输入激活码'),
      (2, '扫描二维码'),
    ]);
    if (entry == null || !context.mounted) return;
    String? scanned;
    if (entry == 2) {
      scanned = await Navigator.of(context).push<String>(
        PageRouteBuilder<String>(
          transitionDuration: Duration.zero,
          reverseTransitionDuration: Duration.zero,
          pageBuilder: (_, _, _) => const _EsimScanner(),
        ),
      );
      if (scanned == null || !context.mounted) return;
    }
    final values = await editFields(context, '下载 eSIM 配置', [
      field('activation_code', 'LPA 激活码', value: scanned ?? '', lines: 3),
      field('confirmation_code', '确认码（可选）', secret: true),
    ], action: '提交');
    if (values == null) return;
    final code = parseEsimActivation(values['activation_code']);
    if (code == null) {
      _feedback('激活码格式有误，请重新扫描或输入完整的 LPA 激活码', error: true);
      return;
    }
    await _perform((api) async {
      final result = await api.request(
        'POST',
        '/esim/download',
        body: {
          'device_id': card['device_id'],
          'slot_index': card['slot_index'],
          'activation_code': code,
          'confirmation_code': values['confirmation_code'],
        },
      );
      if (mounted && _api == api) {
        _update(() => _downloadTask = {...result, 'id': result['task_id']});
      }
      return label(result['message'], '下载任务已提交');
    }, reload: false);
  }

  Future<void> _checkDownload(Object? taskId) => _perform((api) async {
    if (taskId is! int) throw const ApiError(0, '未取得下载任务编号');
    final task = await api.get('/esim/download/$taskId');
    if (mounted && _api == api) _update(() => _downloadTask = task);
    return '已刷新下载状态';
  }, reload: false);
}

class _EsimScanner extends StatefulWidget {
  const _EsimScanner();

  @override
  State<_EsimScanner> createState() => _EsimScannerState();
}

class _EsimScannerState extends State<_EsimScanner> {
  final _camera = MobileScannerController(formats: [BarcodeFormat.qrCode]);
  bool _captured = false;
  bool _invalidCode = false;

  @override
  void dispose() {
    unawaited(_camera.dispose());
    super.dispose();
  }

  @override
  Widget build(BuildContext context) => Surface(
    color: context.colorScheme.surface,
    child: SafeArea(
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          Padding(
            padding: const EdgeInsets.all(14),
            child: Row(
              children: [
                Expanded(child: heading('扫描 eSIM 二维码')),
                TextButton(
                  onPressed: () => Navigator.pop(context),
                  child: const Text('关闭'),
                ),
              ],
            ),
          ),
          Expanded(
            child: MobileScanner(
              controller: _camera,
              errorBuilder: (context, _) =>
                  const Center(child: Text('无法启动相机，请检查权限或手动输入激活码')),
              onDetect: (capture) {
                if (_captured || !mounted) return;
                for (final barcode in capture.barcodes) {
                  final code = parseEsimActivation(barcode.rawValue);
                  if (code == null) continue;
                  _captured = true;
                  Navigator.pop(context, code);
                  return;
                }
                if (!_invalidCode && capture.barcodes.isNotEmpty) {
                  setState(() => _invalidCode = true);
                }
              },
            ),
          ),
          Padding(
            padding: const EdgeInsets.all(16),
            child: Text(
              _invalidCode ? '已读取二维码，但内容不是 eSIM 激活码' : '把 eSIM 二维码放入画面',
              textAlign: TextAlign.center,
            ),
          ),
        ],
      ),
    ),
  );
}
