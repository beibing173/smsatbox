part of 'main.dart';

const _messageGlyph = Glyph([
  GlyphPolyline(
    [
      GlyphVertex(4, 5, 2),
      GlyphVertex(20, 5, 2),
      GlyphVertex(20, 16, 2),
      GlyphVertex(10, 16),
      GlyphVertex(5, 20),
      GlyphVertex(5, 16),
      GlyphVertex(4, 16, 2),
    ],
    closed: true,
    role: GlyphRole.line,
  ),
  GlyphPolyline([GlyphVertex(8, 9), GlyphVertex(16, 9)], role: GlyphRole.line),
  GlyphPolyline([
    GlyphVertex(8, 12),
    GlyphVertex(13, 12),
  ], role: GlyphRole.line),
]);
const _phoneGlyph = Glyph([
  GlyphPolyline(
    [
      GlyphVertex(5, 4, 1),
      GlyphVertex(9, 4, 1),
      GlyphVertex(10.5, 8, 1),
      GlyphVertex(8, 10.5, 1),
      GlyphVertex(13.5, 16, 2),
      GlyphVertex(16, 13.5, 1),
      GlyphVertex(20, 15, 1),
      GlyphVertex(20, 19, 1),
      GlyphVertex(17, 20, 1),
      GlyphVertex(8, 16, 4),
      GlyphVertex(4, 7, 2),
    ],
    closed: true,
    role: GlyphRole.line,
  ),
]);
const _contactGlyph = Glyph([
  GlyphCircle(12, 8, 3.5, role: GlyphRole.line),
  GlyphPolyline([
    GlyphVertex(5, 20),
    GlyphVertex(6, 15, 2),
    GlyphVertex(18, 15, 2),
    GlyphVertex(19, 20),
  ], role: GlyphRole.line),
]);
const _deviceGlyph = Glyph([
  GlyphPolyline(
    [
      GlyphVertex(3, 5, 2),
      GlyphVertex(21, 5, 2),
      GlyphVertex(21, 16, 2),
      GlyphVertex(3, 16, 2),
    ],
    closed: true,
    role: GlyphRole.line,
  ),
  GlyphPolyline([
    GlyphVertex(8, 20),
    GlyphVertex(16, 20),
  ], role: GlyphRole.line),
]);
const _simGlyph = Glyph([
  GlyphPolyline(
    [
      GlyphVertex(6, 3, 1),
      GlyphVertex(14, 3),
      GlyphVertex(19, 8),
      GlyphVertex(19, 21, 1),
      GlyphVertex(6, 21, 1),
    ],
    closed: true,
    role: GlyphRole.line,
  ),
  GlyphPolyline(
    [
      GlyphVertex(9, 11, 1),
      GlyphVertex(16, 11, 1),
      GlyphVertex(16, 17, 1),
      GlyphVertex(9, 17, 1),
    ],
    closed: true,
    role: GlyphRole.line,
  ),
]);
const _settingsGlyph = Glyph([
  GlyphPolyline([GlyphVertex(4, 7), GlyphVertex(20, 7)], role: GlyphRole.line),
  GlyphPolyline([
    GlyphVertex(4, 17),
    GlyphVertex(20, 17),
  ], role: GlyphRole.line),
  GlyphCircle(8, 7, 2, role: GlyphRole.line),
  GlyphCircle(15, 17, 2, role: GlyphRole.line),
]);

class _Pill extends StatelessWidget {
  const _Pill(this.label, {this.active = false});

  final String label;
  final bool active;

  @override
  Widget build(BuildContext context) {
    final colors = context.colorScheme;
    return Surface(
      shape: AppShape.full,
      color: active ? colors.primaryContainer : colors.surfaceContainerHigh,
      child: Padding(
        padding: const EdgeInsets.symmetric(horizontal: 10, vertical: 4),
        child: Text(
          label,
          style: AppTextStyle.caption1
              .of(context)
              .copyWith(
                color: active
                    ? colors.onPrimaryContainer
                    : colors.onSurfaceVariant,
              ),
        ),
      ),
    );
  }
}

class _Notice extends StatelessWidget {
  const _Notice(this.message, {required this.error, required this.onClose});

  final String message;
  final bool error;
  final VoidCallback onClose;

  @override
  Widget build(BuildContext context) {
    final colors = context.colorScheme;
    return Semantics(
      liveRegion: true,
      child: Surface(
        shape: AppShape.md,
        color: error ? colors.errorContainer : colors.primaryContainer,
        child: Padding(
          padding: const EdgeInsets.fromLTRB(14, 5, 8, 5),
          child: Row(
            children: [
              Expanded(
                child: Text(
                  message,
                  style: TextStyle(
                    color: error
                        ? colors.onErrorContainer
                        : colors.onPrimaryContainer,
                  ),
                ),
              ),
              TextButton(onPressed: onClose, child: const Text('关闭')),
            ],
          ),
        ),
      ),
    );
  }
}

class _CardContent extends StatelessWidget {
  const _CardContent({required this.child});

  final Widget child;

  @override
  Widget build(BuildContext context) => Card(
    inert: true,
    radius: 18,
    padding: const EdgeInsets.all(16),
    child: child,
  );
}

Widget _valueRow(String label, Object? value) => DecorationListItem(
  title: Text(label),
  subtitle: SelectableText(textValue(value)),
);

Widget _actionRow(String label, VoidCallback? action, {String? detail}) =>
    DecorationListItem(
      title: Text(label),
      subtitle: detail == null ? null : Text(detail),
      trailing: const GlyphIcon(Glyphs.chevronForward, size: 16),
      onPressed: action,
    );

typedef _Field = ({
  String key,
  String label,
  String value,
  bool secret,
  int lines,
});

_Field _field(
  String key,
  String label, [
  String value = '',
  bool secret = false,
  int lines = 1,
]) => (key: key, label: label, value: value, secret: secret, lines: lines);

class _Editor extends StatefulWidget {
  const _Editor({
    required this.title,
    required this.fields,
    required this.save,
    this.action = '保存',
    this.test,
    this.enabled,
    this.choice,
    this.choices = const [],
  });

  final String title;
  final String action;
  final List<_Field> fields;
  final Future<void> Function(Json) save;
  final Future<Object?> Function(Json)? test;
  final bool? enabled;
  final int? choice;
  final List<(int, String)> choices;

  @override
  State<_Editor> createState() => _EditorState();
}

class _EditorState extends State<_Editor> {
  late final _controllers = {
    for (final field in widget.fields)
      field.key: TextEditingController(text: field.value),
  };
  late bool? _enabled = widget.enabled;
  late int? _choice = widget.choice;
  bool _busy = false;
  bool _error = false;
  String? _status;

  @override
  void dispose() {
    for (final controller in _controllers.values) {
      controller.dispose();
    }
    super.dispose();
  }

  Future<void> _submit({bool check = false}) async {
    setState(() {
      _busy = true;
      _status = null;
    });
    final values = <String, dynamic>{
      for (final item in _controllers.entries) item.key: item.value.text,
      if (_enabled != null) 'enabled': _enabled,
      if (_choice != null) 'choice': _choice,
    };
    try {
      if (check) {
        final result = await widget.test!(values);
        if (mounted)
          setState(() {
            _error = false;
            _status = textValue(result, '连接成功');
          });
      } else {
        await widget.save(values);
        if (mounted) Navigator.pop(context, true);
      }
    } catch (error) {
      if (mounted)
        setState(() {
          _error = true;
          _status = error.toString();
        });
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  @override
  Widget build(BuildContext context) => AlertDialog(
    title: widget.title,
    child: ConstrainedBox(
      constraints: const BoxConstraints(maxWidth: 465),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        mainAxisSize: MainAxisSize.min,
        spacing: 12,
        children: [
          if (_enabled case final enabled?)
            ListRow(
              title: const Text('启用'),
              trailing: Switch(
                value: enabled,
                onChanged: _busy
                    ? null
                    : (value) => setState(() => _enabled = value),
              ),
            ),
          if (_choice case final choice?)
            Wrap(
              spacing: 6,
              runSpacing: 6,
              children: [
                for (final (value, label) in widget.choices)
                  if (value == choice)
                    FilledButton(
                      onPressed: _busy ? null : () {},
                      child: Text(label),
                    )
                  else
                    OutlinedButton(
                      onPressed: _busy
                          ? null
                          : () => setState(() => _choice = value),
                      child: Text(label),
                    ),
              ],
            ),
          for (final field in widget.fields)
            Column(
              crossAxisAlignment: CrossAxisAlignment.stretch,
              spacing: 5,
              children: [
                Text(field.label),
                FilledInputTheme(
                  child: TextField(
                    controller: _controllers[field.key],
                    readOnly: _busy,
                    obscureText: field.secret,
                    enableSuggestions: !field.secret,
                    autocorrect: false,
                    enableIMEPersonalizedLearning: !field.secret,
                    maxLines: field.lines,
                  ),
                ),
              ],
            ),
          if (_status case final status?)
            Text(
              status,
              style: TextStyle(
                color: _error
                    ? context.colorScheme.error
                    : context.colorScheme.primary,
              ),
            ),
        ],
      ),
    ),
    actions: [
      TextButton(
        onPressed: _busy ? null : () => Navigator.pop(context),
        child: const Text('取消'),
      ),
      if (widget.test != null)
        TextButton(
          onPressed: _busy ? null : () => _submit(check: true),
          child: const Text('测试连接'),
        ),
      TextButton(
        onPressed: _busy ? null : _submit,
        child: Text(_busy ? '处理中…' : widget.action),
      ),
    ],
  );
}

Future<bool> _confirm(
  BuildContext context,
  String title,
  String detail,
  String action,
) async =>
    await showFloatingDialog<bool>(
      context: context,
      child: Builder(
        builder: (context) => AlertDialog(
          title: title,
          destructive: true,
          child: Text(detail),
          actions: [
            TextButton(
              onPressed: () => Navigator.pop(context, false),
              child: const Text('取消'),
            ),
            TextButton(
              onPressed: () => Navigator.pop(context, true),
              child: Text(action),
            ),
          ],
        ),
      ),
    ) ??
    false;

class _ChineseUi extends UiLocalizations {
  static const delegate = _ChineseDelegate();
  @override
  String get back => '返回';
  @override
  String get cancel => '取消';
  @override
  String get clearSearch => '清除搜索';
  @override
  String get close => '关闭';
  @override
  String get copy => '复制';
  @override
  String get cut => '剪切';
  @override
  String get dialog => '对话框';
  @override
  String get hidePassword => '隐藏密码';
  @override
  String get more => '更多';
  @override
  String get noSearchResults => '没有搜索结果';
  @override
  String get paste => '粘贴';
  @override
  String get reset => '重置';
  @override
  String get select => '选择';
  @override
  String get search => '搜索';
  @override
  String get selectAll => '全选';
  @override
  String get showLess => '收起';
  @override
  String get showMore => '展开';
  @override
  String get showPassword => '显示密码';
  @override
  String get sort => '排序';
  @override
  String get submit => '提交';
}

class _ChineseDelegate extends LocalizationsDelegate<UiLocalizations> {
  const _ChineseDelegate();

  @override
  bool isSupported(Locale locale) => locale.languageCode == 'zh';
  @override
  Future<UiLocalizations> load(Locale locale) async => _ChineseUi();
  @override
  bool shouldReload(_ChineseDelegate old) => false;
}
