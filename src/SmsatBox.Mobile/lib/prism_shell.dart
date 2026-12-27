import 'dart:math' as math;

import 'package:flutter/foundation.dart';
import 'package:flutter/widgets.dart';
import 'package:prism_ui/icons/icons.dart';
import 'package:prism_ui/prism_ui.dart';

class ChineseUi extends UiLocalizations {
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
  Future<UiLocalizations> load(Locale locale) => SynchronousFuture(ChineseUi());

  @override
  bool shouldReload(_ChineseDelegate old) => false;
}

abstract final class AppGlyphs {
  // The toolbar requests filled glyphs; the arrow's open paths must stay strokes.
  static const refresh = Glyph([
    GlyphArc(
      12,
      12,
      7.78,
      math.pi * .19,
      math.pi * 1.666,
      role: GlyphRole.line,
    ),
    GlyphPolyline([
      GlyphVertex(19, 5),
      GlyphVertex(19, 8.6, .4),
      GlyphVertex(15.4, 8.6),
    ], role: GlyphRole.line),
  ]);

  static const inbox = Glyph([
    GlyphPolyline([
      GlyphVertex(4, 5, 2),
      GlyphVertex(20, 5, 2),
      GlyphVertex(20, 16, 2),
      GlyphVertex(11, 16),
      GlyphVertex(6, 20),
      GlyphVertex(6, 16),
      GlyphVertex(4, 16, 2),
    ], closed: true),
    GlyphPolyline([GlyphVertex(8, 9), GlyphVertex(16, 9)]),
    GlyphPolyline([GlyphVertex(8, 12), GlyphVertex(13, 12)]),
  ]);
  static const sim = Glyph([
    GlyphPolyline([
      GlyphVertex(6, 3, 1.5),
      GlyphVertex(14, 3),
      GlyphVertex(19, 8),
      GlyphVertex(19, 21, 1.5),
      GlyphVertex(6, 21, 1.5),
    ], closed: true),
    GlyphPolyline([
      GlyphVertex(9, 11, 1),
      GlyphVertex(16, 11, 1),
      GlyphVertex(16, 17, 1),
      GlyphVertex(9, 17, 1),
    ], closed: true),
    GlyphPolyline([GlyphVertex(12.5, 11), GlyphVertex(12.5, 17)]),
  ]);
  static const settings = Glyph([
    GlyphPolyline([GlyphVertex(4, 7), GlyphVertex(20, 7)]),
    GlyphPolyline([GlyphVertex(4, 17), GlyphVertex(20, 17)]),
    GlyphCircle(9, 7, 2.5),
    GlyphCircle(15, 17, 2.5),
  ]);
  static const call = Glyph([
    GlyphPolyline([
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
    ], closed: true),
  ]);
}

class MobileScaffold extends StatelessWidget {
  const MobileScaffold({
    super.key,
    required this.title,
    required this.body,
    this.onBack,
    this.actions = const [],
    this.loading = false,
  });

  final String title;
  final WidgetBuilder body;
  final VoidCallback? onBack;
  final List<Widget> actions;
  final bool loading;

  @override
  Widget build(BuildContext context) {
    final background = SurfaceLevel.page.colorOf(context.colorScheme);
    return PrismScaffold(
      backgroundColor: background,
      bar: ScaffoldBar(
        isCompact: false,
        loading: AlwaysStoppedAnimation<bool>(loading),
        listenable: const AlwaysStoppedAnimation<int>(0),
        backgroundColor: background,
        builder: (context) => TonalButtonTheme(
          glass: LiquidGlassScope.of(context),
          child: AppBar(
            clipBehavior: Clip.none,
            titleSpacing: onBack == null ? context.listInsets.leading : 0,
            titleTextStyle:
                (onBack == null
                        ? AppTextStyle.pageTitle
                        : AppTextStyle.headline)
                    .of(context)
                    .copyWith(color: context.colorScheme.onSurface),
            leading: onBack == null
                ? null
                : Center(
                    child: BarItemPresence(
                      child: ElasticPress(
                        child: AppBarActionButton(
                          data: IconButtonData(
                            glyph: Glyphs.arrowBack,
                            tooltip: UiLocalizations.of(context).back,
                            onPressed: onBack,
                          ),
                        ),
                      ),
                    ),
                  ),
            title: BarItemPresence.title(child: Text(title)),
            actions: actions.isEmpty
                ? const []
                : genActions([
                    for (final action in actions)
                      BarItemPresence(child: ElasticPress(child: action)),
                  ], edge: AppBarActionEdge.container),
          ),
        ),
      ),
      body: Builder(builder: body),
    );
  }
}

class Tag extends StatelessWidget {
  const Tag(this.text, {super.key, this.highlight = false});

  final String text;
  final bool highlight;

  @override
  Widget build(BuildContext context) {
    final colors = context.colorScheme;
    return DecoratedBox(
      decoration: ShapeDecoration(
        color: highlight
            ? colors.primaryContainer
            : colors.surfaceContainerHigh,
        shape: AppShape.full,
      ),
      child: Padding(
        padding: const EdgeInsets.symmetric(horizontal: 9, vertical: 5),
        child: Text(
          text,
          style: TextStyle(
            color: highlight
                ? colors.onPrimaryContainer
                : colors.onSurfaceVariant,
            fontSize: 11,
            fontWeight: FontWeight.w600,
          ),
        ),
      ),
    );
  }
}

class SectionCard extends StatelessWidget {
  const SectionCard({super.key, required this.child});

  final Widget child;

  @override
  Widget build(BuildContext context) => Card(
    inert: true,
    radius: 20,
    fill: context.colorScheme.surfaceContainerLow,
    padding: const EdgeInsets.all(16),
    child: child,
  );
}

class Field extends StatelessWidget {
  const Field(
    this.label,
    this.controller, {
    super.key,
    this.secret = false,
    this.hint,
    this.type,
    this.lines = 1,
    this.onSubmitted,
  });

  final String label;
  final TextEditingController controller;
  final bool secret;
  final String? hint;
  final TextInputType? type;
  final int lines;
  final VoidCallback? onSubmitted;

  @override
  Widget build(BuildContext context) => Column(
    crossAxisAlignment: CrossAxisAlignment.stretch,
    children: [
      Text(
        label,
        style: const TextStyle(fontWeight: FontWeight.w600, fontSize: 13),
      ),
      const SizedBox(height: 5),
      FilledInputTheme(
        child: TextField(
          controller: controller,
          decoration: InputDecoration(hintText: hint),
          keyboardType: type,
          maxLines: lines,
          minLines: lines > 1 ? 2 : null,
          obscureText: secret,
          enableSuggestions: !secret,
          autocorrect: false,
          enableIMEPersonalizedLearning: !secret,
          onSubmitted: onSubmitted == null ? null : (_) => onSubmitted!(),
        ),
      ),
    ],
  );
}

Widget muted(BuildContext context, String text) => Text(
  text,
  style: TextStyle(color: context.colorScheme.onSurfaceVariant, fontSize: 13),
);

Widget heading(String text) => Text(
  text,
  style: const TextStyle(fontSize: 18, fontWeight: FontWeight.w700),
);

Future<bool> confirm(
  BuildContext context,
  String title,
  String body, {
  String action = '确认',
  bool destructive = false,
}) async =>
    await showFloatingDialog<bool>(
      context: context,
      child: Builder(
        builder: (context) => AlertDialog(
          title: title,
          destructive: destructive,
          child: Text(body),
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

typedef FieldSpec = ({
  String key,
  String label,
  String value,
  bool secret,
  int lines,
});

Future<Map<String, String>?> editFields(
  BuildContext context,
  String title,
  List<FieldSpec> fields, {
  String action = '保存',
}) => showFloatingDialog<Map<String, String>>(
  context: context,
  child: _FieldsDialog(title: title, fields: fields, action: action),
);

FieldSpec field(
  String key,
  String label, {
  String value = '',
  bool secret = false,
  int lines = 1,
}) => (key: key, label: label, value: value, secret: secret, lines: lines);

class _FieldsDialog extends StatefulWidget {
  const _FieldsDialog({
    required this.title,
    required this.fields,
    required this.action,
  });

  final String title;
  final List<FieldSpec> fields;
  final String action;

  @override
  State<_FieldsDialog> createState() => _FieldsDialogState();
}

class _FieldsDialogState extends State<_FieldsDialog> {
  late final controllers = {
    for (final item in widget.fields)
      item.key: TextEditingController(text: item.value),
  };

  @override
  void dispose() {
    for (final controller in controllers.values) {
      controller.dispose();
    }
    super.dispose();
  }

  @override
  Widget build(BuildContext context) => Padding(
    padding: EdgeInsets.only(bottom: MediaQuery.viewInsetsOf(context).bottom),
    child: Center(
      child: Padding(
        padding: const EdgeInsets.symmetric(horizontal: 20, vertical: 12),
        child: ConstrainedBox(
          constraints: const BoxConstraints(maxWidth: 420),
          child: SingleChildScrollView(
            child: Surface(
              color: context.colorScheme.surfaceContainerLowest,
              shape: const RoundedSuperellipseBorder(
                borderRadius: BorderRadius.all(Radius.circular(24)),
              ),
              child: Padding(
                padding: const EdgeInsets.all(20),
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.stretch,
                  spacing: 14,
                  children: [
                    heading(widget.title),
                    for (final item in widget.fields)
                      Field(
                        item.label,
                        controllers[item.key]!,
                        secret: item.secret,
                        lines: item.lines,
                      ),
                    Align(
                      alignment: Alignment.centerRight,
                      child: Wrap(
                        spacing: 8,
                        children: [
                          TextButton(
                            onPressed: () => Navigator.pop(context),
                            child: const Text('取消'),
                          ),
                          FilledButton(
                            onPressed: () => Navigator.pop(context, {
                              for (final entry in controllers.entries)
                                entry.key: entry.value.text.trim(),
                            }),
                            child: Text(widget.action),
                          ),
                        ],
                      ),
                    ),
                  ],
                ),
              ),
            ),
          ),
        ),
      ),
    ),
  );
}
