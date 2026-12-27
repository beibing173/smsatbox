// SPDX-License-Identifier: GPL-3.0-only
// The tab pager and snapshot fade are adapted from FlClash's lib/pages/home.dart
// at 3bd22c49e67c1ae805a6278d102bd317435ad844.
part of 'main.dart';

enum _PageMotion { fade, slide, off }

const _mainTabCount = 3;

class _MobileTabDeck extends StatefulWidget {
  const _MobileTabDeck({
    required this.index,
    required this.motion,
    required this.pageBuilder,
  });

  final int index;
  final _PageMotion motion;
  final IndexedWidgetBuilder pageBuilder;

  @override
  State<_MobileTabDeck> createState() => _MobileTabDeckState();
}

class _MobileTabDeckState extends State<_MobileTabDeck> {
  late final _controller = PageController(
    initialPage: widget.index,
    keepPage: false,
  );
  final _switching = ValueNotifier(false);
  List<int>? _order;
  int _generation = 0;

  @override
  void didUpdateWidget(covariant _MobileTabDeck oldWidget) {
    super.didUpdateWidget(oldWidget);
    if (widget.index != oldWidget.index || widget.motion != oldWidget.motion) {
      unawaited(_goTo(widget.index));
    }
  }

  Future<void> _goTo(int destination) async {
    if (!_controller.hasClients) {
      WidgetsBinding.instance.addPostFrameCallback((_) {
        if (mounted && widget.index == destination && _controller.hasClients) {
          unawaited(_goTo(destination));
        }
      });
      return;
    }
    final generation = ++_generation;
    final visiblePage = _controller.page ?? destination.toDouble();
    if (_order == null && (visiblePage - destination).abs() < .001) {
      if (_switching.value) _controller.jumpToPage(destination);
      _switching.value = false;
      return;
    }
    final visualPosition = visiblePage.round();
    final source = _order?[visualPosition] ?? visualPosition;
    _switching.value = true;

    // Undo an interrupted reorder before using the displayed page as a source.
    if (_order != null) {
      setState(() => _order = null);
      _controller.jumpToPage(source);
    }
    if (widget.motion == _PageMotion.off) {
      _controller.jumpToPage(destination);
      _switching.value = false;
      return;
    }

    if ((destination - source).abs() > 1) {
      // A dock tap from the first to the last tab should not reveal the middle.
      final neighbor = destination > source ? destination - 1 : destination + 1;
      setState(() {
        _order = List<int>.generate(_mainTabCount, (index) => index)
          ..[source] = neighbor
          ..[neighbor] = source;
      });
      _controller.jumpToPage(neighbor);
    }
    final fade = widget.motion == _PageMotion.fade;
    await _controller.animateToPage(
      destination,
      duration: fade ? fadeTabDuration : kTabScrollDuration,
      curve: fade ? fadeTabCurve : Curves.easeOut,
    );
    if (!mounted || generation != _generation) return;
    _switching.value = false;
    if (_order != null) setState(() => _order = null);
  }

  @override
  void dispose() {
    _controller.dispose();
    _switching.dispose();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) => ValueListenableBuilder<bool>(
    valueListenable: _switching,
    builder: (_, switching, child) =>
        IgnorePointer(ignoring: switching, child: child),
    child: PageView.builder(
      controller: _controller,
      physics: const NeverScrollableScrollPhysics(),
      itemCount: _mainTabCount,
      findChildIndexCallback: (key) {
        if (key is! ValueKey<int>) return null;
        return _order?.indexOf(key.value) ?? key.value;
      },
      itemBuilder: (context, position) {
        final logicalIndex = _order?[position] ?? position;
        final active = logicalIndex == widget.index;
        return _TabSnapshot(
          key: ValueKey(logicalIndex),
          controller: _controller,
          switching: _switching,
          position: position,
          fade: widget.motion == _PageMotion.fade,
          child: KeepScope(
            child: TickerMode(
              enabled: active,
              child: ExcludeFocus(
                excluding: !active,
                child: ExcludeSemantics(
                  excluding: !active,
                  child: KeyboardInsetHold(
                    child: widget.pageBuilder(context, logicalIndex),
                  ),
                ),
              ),
            ),
          ),
        );
      },
    ),
  );
}

class _TabSnapshot extends StatefulWidget {
  const _TabSnapshot({
    super.key,
    required this.controller,
    required this.switching,
    required this.position,
    required this.fade,
    required this.child,
  });

  final PageController controller;
  final ValueListenable<bool> switching;
  final int position;
  final bool fade;
  final Widget child;

  @override
  State<_TabSnapshot> createState() => _TabSnapshotState();
}

class _TabSnapshotState extends State<_TabSnapshot> {
  final _snapshot = SnapshotController();
  final _painter = _TabSnapshotPainter();

  double get _displacement {
    if (!widget.controller.hasClients) return 0;
    final metrics = widget.controller.position;
    if (!metrics.hasContentDimensions || metrics.viewportDimension == 0)
      return 0;
    final page = metrics.pixels / metrics.viewportDimension;
    return (widget.position - page).clamp(-1.0, 1.0);
  }

  @override
  void dispose() {
    _painter.dispose();
    _snapshot.dispose();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) => AnimatedBuilder(
    animation: Listenable.merge([widget.controller, widget.switching]),
    builder: (_, child) {
      final displacement = _displacement;
      _snapshot.allowSnapshotting =
          widget.switching.value || displacement.abs() > .001;
      final fadeOffset = widget.fade ? displacement : 0.0;
      _painter.opacity = 1 - fadeOffset.abs();
      // Cancel the pager's X motion in fade mode, without touching the dock.
      return FractionalTranslation(
        translation: Offset(-fadeOffset, 0),
        child: child,
      );
    },
    child: SnapshotWidget(
      controller: _snapshot,
      painter: _painter,
      mode: SnapshotMode.permissive,
      autoresize: true,
      child: LiquidGlassHost(
        enabled: LiquidGlassScope.of(context),
        child: widget.child,
      ),
    ),
  );
}

class _TabSnapshotPainter extends SnapshotPainter {
  final _liveOpacity = LayerHandle<OpacityLayer>();
  double _opacity = 1;

  set opacity(double value) {
    if (_opacity == value) return;
    _opacity = value;
    notifyListeners();
  }

  @override
  void dispose() {
    _liveOpacity.layer = null;
    super.dispose();
  }

  @override
  void paintSnapshot(
    PaintingContext context,
    Offset offset,
    Size size,
    ui.Image image,
    Size sourceSize,
    double pixelRatio,
  ) {
    _liveOpacity.layer = null;
    final alpha = ui.Color.getAlphaFromOpacity(_opacity);
    if (alpha == 0) return;
    context.canvas.drawImageRect(
      image,
      Offset.zero & sourceSize,
      offset & size,
      Paint()
        ..filterQuality = FilterQuality.medium
        ..color = Color.fromARGB(alpha, 0, 0, 0),
    );
  }

  @override
  void paint(
    PaintingContext context,
    Offset offset,
    Size size,
    PaintingContextCallback painter,
  ) {
    final alpha = ui.Color.getAlphaFromOpacity(_opacity);
    if (alpha == 0 || alpha == 255) {
      _liveOpacity.layer = null;
      if (alpha == 255) painter(context, offset);
      return;
    }
    _liveOpacity.layer = context.pushOpacity(
      offset,
      alpha,
      painter,
      oldLayer: _liveOpacity.layer,
    );
  }

  @override
  bool shouldRepaint(_TabSnapshotPainter oldPainter) =>
      oldPainter._opacity != _opacity;
}

class _MobileDetailPage extends Page<void> {
  _MobileDetailPage(this.screen, this.child) : super(key: ValueKey(screen));

  final int screen;
  final Widget child;

  @override
  Route<void> createRoute(BuildContext context) => CardPageRoute<void>(
    settings: this,
    builder: (context) =>
        (ModalRoute.of(context)!.settings as _MobileDetailPage).child,
  );
}
