part of 'main.dart';

const _serverKinds = [(1, '自建 SMSATBOX'), (2, '涂鸦云'), (3, '通用 Webhook')];
const _tuyaRegions = [
  (0, '中国'),
  (1, '美西'),
  (2, '美东'),
  (3, '中欧'),
  (4, '西欧'),
  (5, '印度'),
  (99, '自定义'),
];
const _themeModes = [(0, '跟随系统'), (2, '浅色'), (1, '深色')];

extension _DesktopSettings on _SmsatDesktopState {
  Widget _settingsView(BuildContext context) {
    final servers = objects(_settings['servers']);
    final webUrl = textValue(_settings['webUrl'], '');
    return _body([
      generateSection(
        title: '偏好',
        items: [
          _actionRow(
            '外观',
            _busy ? null : () => _editGeneral(context),
            detail: _themeModes
                .firstWhere(
                  (mode) => mode.$1 == (_settings['themeMode'] ?? 0),
                  orElse: () => _themeModes.first,
                )
                .$2,
          ),
          _actionRow(
            '设备名称',
            _busy ? null : () => _editGeneral(context),
            detail: textValue(_settings['deviceName'], 'SMSATBOX'),
          ),
        ],
      ),
      generateSection(
        title: '上报服务端',
        items: [
          for (final (index, server) in servers.indexed)
            _actionRow(
              textValue(server['name'], '上报服务端'),
              _busy ? null : () => _serverActions(context, index, server),
              detail:
                  '${_kindLabel(server['kind'])}  ·  ${server['enabled'] == true ? '启用' : '停用'}',
            ),
          _actionRow('添加服务端', _busy ? null : () => _newServer(context)),
        ],
      ),
      generateSection(
        title: '局域网访问',
        items: [
          _actionRow(
            '局域网服务',
            _busy ? null : () => _editWeb(context),
            detail: _settings['webEnabled'] == true
                ? textValue(webUrl, '已启用')
                : '关闭',
          ),
          if (webUrl.isNotEmpty)
            _actionRow(
              '在浏览器打开',
              _busy ? null : () => _run('openWeb', refresh: false),
            ),
        ],
      ),
      generateSection(
        title: '数据',
        items: [
          _valueRow('数据库', _settings['databasePath']),
          _actionRow('导出 CSV', _busy ? null : _exportCsv),
          _valueRow('彩信', 'ML307A 收到彩信时显示通知，可用手机查看正文。'),
        ],
      ),
      generateSection(
        title: '关于',
        items: [
          _valueRow('SMSATBOX', 'v$desktopVersion'),
          _actionRow('检查更新', _busy ? null : () => _checkUpdate(context)),
          _actionRow(
            '项目',
            _busy ? null : () => _run('openProject', refresh: false),
            detail: 'github.com/beibing173/smsatbox',
          ),
          _actionRow(
            'UI',
            _busy ? null : () => _run('openUi', refresh: false),
            detail: 'github.com/chen08209/prism_ui',
          ),
        ],
      ),
    ]);
  }

  Future<void> _editGeneral(BuildContext context) async {
    final result = await showFloatingDialog<bool>(
      context: context,
      child: _Editor(
        title: '外观与设备名称',
        fields: [
          _field(
            'deviceName',
            '设备名称',
            textValue(_settings['deviceName'], 'SMSATBOX'),
          ),
        ],
        choice: _settings['themeMode'] as int? ?? 0,
        choices: _themeModes,
        save: (values) async => widget.request('saveGeneral', {
          'deviceName': values['deviceName'],
          'themeMode': values['choice'],
        }),
      ),
    );
    if (result == true && mounted) await _refresh();
  }

  Future<void> _editWeb(BuildContext context) async {
    final result = await showFloatingDialog<bool>(
      context: context,
      child: _Editor(
        title: '局域网服务',
        enabled: _settings['webEnabled'] == true,
        fields: [
          _field('port', '端口', textValue(_settings['webPort'], '8899')),
          _field(
            'code',
            '访问口令',
            textValue(_settings['webAccessCode'], ''),
            true,
          ),
        ],
        choice: _settings['webBind'] == '0.0.0.0' ? 1 : 0,
        choices: const [(0, '仅本机'), (1, '局域网')],
        save: (values) async {
          final port = int.tryParse(textValue(values['port'], ''));
          if (port == null) throw const DesktopHostException('请输入有效的端口');
          await widget.request('saveWeb', {
            'port': port,
            'code': values['code'],
            'enabled': values['enabled'],
            'bind': values['choice'] == 1 ? '0.0.0.0' : '127.0.0.1',
          });
        },
      ),
    );
    if (result == true && mounted) await _refresh();
  }

  Future<void> _newServer(BuildContext context) async {
    final kind = await showFloatingDialog<int>(
      context: context,
      child: Builder(
        builder: (context) => AlertDialog(
          title: '添加服务端',
          child: Column(
            mainAxisSize: MainAxisSize.min,
            crossAxisAlignment: CrossAxisAlignment.stretch,
            spacing: 8,
            children: [
              for (final (kind, label) in _serverKinds)
                OutlinedButton(
                  onPressed: () => Navigator.pop(context, kind),
                  child: Text(label),
                ),
            ],
          ),
        ),
      ),
    );
    if (kind != null && context.mounted)
      await _editServer(context, -1, {'kind': kind, 'enabled': true});
  }

  Future<void> _serverActions(
    BuildContext context,
    int index,
    Json server,
  ) async {
    final action = await showFloatingDialog<String>(
      context: context,
      child: Builder(
        builder: (context) => AlertDialog(
          title: textValue(server['name'], '服务端'),
          child: Text(_kindLabel(server['kind'])),
          actions: [
            TextButton(
              onPressed: () => Navigator.pop(context, 'delete'),
              child: const Text('删除'),
            ),
            TextButton(
              onPressed: () => Navigator.pop(context, 'edit'),
              child: const Text('编辑'),
            ),
          ],
        ),
      ),
    );
    if (!context.mounted) return;
    if (action == 'edit') {
      await _editServer(context, index, server);
    } else if (action == 'delete' &&
        await _confirm(context, '删除服务端', '这项上报配置将被删除。', '删除') &&
        mounted) {
      await _run('deleteServer', payload: {'index': index});
    }
  }

  Future<void> _editServer(BuildContext context, int index, Json server) async {
    final kind = server['kind'];
    final tuya = kind == 2;
    if (!_serverKinds.any((item) => item.$1 == kind)) {
      _feedback('此服务端类型仅支持查看或删除', error: true);
      return;
    }
    Json config(Json values) => {
      ...server,
      ...values,
      if (tuya) 'tuyaRegion': values['choice'],
    };
    final result = await showFloatingDialog<bool>(
      context: context,
      child: _Editor(
        title: _kindLabel(kind),
        enabled: server['enabled'] == true,
        choice: tuya ? (server['tuyaRegion'] as int? ?? 0) : null,
        choices: _tuyaRegions,
        fields: [
          _field('name', '名称', textValue(server['name'], '')),
          if (tuya) ...[
            _field('accessId', 'Access ID', textValue(server['accessId'], '')),
            _field(
              'accessSecret',
              'Access Secret',
              textValue(server['accessSecret'], ''),
              true,
            ),
            _field(
              'tuyaDeviceId',
              '设备 ID',
              textValue(server['tuyaDeviceId'], ''),
            ),
            _field(
              'tuyaCustomHost',
              '自定义域名',
              textValue(server['tuyaCustomHost'], ''),
            ),
          ] else ...[
            _field('url', '服务端地址', textValue(server['url'], '')),
            if (kind == 1)
              _field('token', '设备令牌', textValue(server['token'], ''), true),
            if (kind == 3)
              _field(
                'headers',
                '请求头',
                textValue(server['headers'], ''),
                false,
                3,
              ),
          ],
        ],
        save: (values) async => widget.request('saveServer', {
          'index': index,
          'config': config(values),
        }),
        test: (values) =>
            widget.request('testServer', {'config': config(values)}),
      ),
    );
    if (result == true && mounted) await _refresh();
  }

  Future<void> _exportCsv() async {
    final count = await _run('exportCsvWithDialog', refresh: false);
    if (count is int && mounted) _feedback('已导出 $count 条记录');
  }

  Future<void> _checkUpdate(BuildContext context) async {
    final release = object(
      await _run(
        'checkUpdate',
        payload: {'version': desktopVersion},
        refresh: false,
      ),
    );
    if (release.isEmpty || !context.mounted) return;
    final newer = release['newer'] == true;
    final open = await showFloatingDialog<bool>(
      context: context,
      child: Builder(
        builder: (context) => AlertDialog(
          title: newer ? '发现新版本' : '已是最新版本',
          child: Text(
            newer
                ? '当前版本 v$desktopVersion\n最新版本 ${release['tag']}'
                : '当前版本 v$desktopVersion',
          ),
          actions: [
            TextButton(
              onPressed: () => Navigator.pop(context),
              child: Text(newer ? '稍后' : '关闭'),
            ),
            if (newer)
              TextButton(
                onPressed: () => Navigator.pop(context, true),
                child: const Text('查看发布详情'),
              ),
          ],
        ),
      ),
    );
    if (open == true && mounted)
      await _run(
        'openRelease',
        payload: {'tag': release['tag']},
        refresh: false,
      );
  }
}

String _kindLabel(Object? kind) => _serverKinds
    .firstWhere((item) => item.$1 == kind, orElse: () => (0, '其他服务端'))
    .$2;
