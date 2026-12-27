import 'dart:async';
import 'dart:convert';
import 'dart:io';

typedef Json = Map<String, dynamic>;
typedef DesktopRequest =
    Future<Object?> Function(String command, [Json payload]);

class DesktopHostException implements Exception {
  const DesktopHostException(this.message);

  final String message;

  @override
  String toString() => message;
}

class DesktopHostClient {
  DesktopHostClient({String? executable, this.dataDirectory})
    : executable =
          executable ??
          Platform.environment['SMSATBOX_DESKTOP_HOST'] ??
          File(Platform.resolvedExecutable).parent.uri
              .resolve('desktop_host/SmsatBox.DesktopHost.exe')
              .toFilePath();

  final String executable;
  final String? dataDirectory;
  final _pending = <int, Completer<Object?>>{};
  Process? _process;
  Future<Process>? _starting;
  int _sequence = 0;
  bool _disposed = false;

  Future<Process> _start() async {
    if (_disposed) throw const DesktopHostException('桌面后台已关闭');
    if (!await File(executable).exists()) {
      throw const DesktopHostException('找不到 SMSATBOX 桌面后台');
    }
    final process = await Process.start(executable, [
      '--stdio',
      if (dataDirectory != null) ...[
        '--data-dir',
        Directory(dataDirectory!).absolute.path,
      ],
    ], workingDirectory: File(Platform.resolvedExecutable).parent.path);
    unawaited(process.stderr.drain<void>());
    if (_disposed) {
      process.kill();
      throw const DesktopHostException('桌面后台已关闭');
    }
    _process = process;
    unawaited(
      process.stdin.done.then<void>(
        (_) {},
        onError: (Object _) => _disconnect(process),
      ),
    );
    process.stdout
        .transform(utf8.decoder)
        .transform(const LineSplitter())
        .listen(
          _handleLine,
          onError: (Object _) => _disconnect(process),
          onDone: () => _disconnect(process),
          cancelOnError: true,
        );
    return process;
  }

  Future<Object?> request(String command, [Json payload = const {}]) async {
    Process? process = _process;
    if (process == null) {
      final starting = _starting ??= _start();
      try {
        process = await starting;
      } finally {
        if (identical(_starting, starting)) _starting = null;
      }
    }
    if (_disposed || !identical(_process, process)) {
      throw const DesktopHostException('桌面后台已断开');
    }
    final id = ++_sequence;
    final response = Completer<Object?>();
    _pending[id] = response;
    try {
      process.stdin.writeln(
        jsonEncode({'id': id, 'command': command, 'payload': payload}),
      );
      if (command == 'exportCsvWithDialog') return await response.future;
      return await response.future.timeout(
        const Duration(seconds: 90),
        onTimeout: () => throw const DesktopHostException('桌面后台响应超时'),
      );
    } finally {
      _pending.remove(id);
    }
  }

  void _handleLine(String line) {
    final Json result;
    try {
      final decoded = jsonDecode(line);
      if (decoded is! Json) return;
      result = decoded;
    } on FormatException {
      return;
    }
    final pending = _pending.remove(result['id']);
    if (pending == null) return;
    if (result['error'] case final String message) {
      pending.completeError(DesktopHostException(message));
    } else {
      pending.complete(result['data']);
    }
  }

  void _disconnect(Process process) {
    if (!identical(process, _process)) return;
    _process = null;
    for (final pending in _pending.values) {
      pending.completeError(const DesktopHostException('桌面后台已断开'));
    }
    _pending.clear();
  }

  Future<void> close() async {
    _disposed = true;
    final process = _process;
    if (process == null) return;
    try {
      await process.stdin.close();
      await process.exitCode.timeout(const Duration(seconds: 5));
    } on Exception {
      process.kill();
    }
  }
}

Json object(Object? value) => value is Json ? value : const {};
List<Json> objects(Object? value) =>
    value is List ? value.whereType<Json>().toList() : [];

String textValue(Object? value, [String fallback = '—']) {
  return value == null || '$value'.trim().isEmpty ? fallback : '$value';
}
