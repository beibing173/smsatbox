namespace SmsatBox.Core.Web;

/// <summary>
/// 内置的网页资源（单文件，移动端优先）。
///
/// 设计原则：
///   · 全部内联，不依赖外部 CDN（离线也能用）
///   · 移动端优先，手机上操作顺手
///   · 深浅色跟随系统
///   · 验证码一点即复制
/// </summary>
public static class WebAssets
{
    public const string IndexHtml = """
<!DOCTYPE html>
<html lang="zh-CN">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1,viewport-fit=cover">
<meta name="theme-color" content="#0f141c" media="(prefers-color-scheme:dark)">
<meta name="theme-color" content="#f4f7fb" media="(prefers-color-scheme:light)">
<meta name="apple-mobile-web-app-capable" content="yes">
<title>SMSATBOX</title>
<style>
:root{
  --bg:#f4f7fb; --panel:#fff; --card:#fff; --border:#dce3ed;
  --text:#1a212c; --dim:#6b7788; --accent:#4c8dff;
  --ok:#3dd68c; --warn:#f5a524; --err:#f31260; --purple:#b770ff;
}
@media (prefers-color-scheme:dark){
  :root{
    --bg:#0f141c; --panel:#161c26; --card:#1d2532; --border:#28313f;
    --text:#e8edf5; --dim:#8b97a8;
  }
}
*{box-sizing:border-box;-webkit-tap-highlight-color:transparent}
body{
  margin:0;background:var(--bg);color:var(--text);
  font:15px/1.5 -apple-system,BlinkMacSystemFont,"Segoe UI","Microsoft YaHei",sans-serif;
  padding-bottom:env(safe-area-inset-bottom);
}

/* 顶栏 */
header{
  position:sticky;top:0;z-index:10;background:var(--panel);
  border-bottom:1px solid var(--border);padding:14px 16px;
  padding-top:calc(14px + env(safe-area-inset-top));
}
.brand{display:flex;align-items:center;gap:10px}
.logo{
  width:34px;height:34px;border-radius:9px;background:var(--accent);
  display:flex;align-items:center;justify-content:center;color:#fff;font-size:17px;
}
.brand-t{font-weight:700;font-size:15px}
.brand-s{font-size:11px;color:var(--dim)}
.stats{display:flex;gap:16px;margin-top:12px;font-size:12px;color:var(--dim)}
.stats b{color:var(--text);font-size:15px;display:block}
.stats .unread b{color:var(--accent)}
.stats .missed b{color:var(--err)}

/* 筛选 */
.filters{
  display:flex;gap:8px;padding:12px 16px;overflow-x:auto;
  border-bottom:1px solid var(--border);background:var(--panel);
}
.chip{
  padding:6px 14px;border-radius:16px;border:1px solid var(--border);
  background:transparent;color:var(--dim);font-size:13px;white-space:nowrap;
  cursor:pointer;transition:.15s;
}
.chip.on{background:var(--accent);color:#fff;border-color:var(--accent)}

/* 列表 */
.list{padding:12px 12px 80px}
.msg{
  background:var(--card);border-radius:12px;padding:14px;margin-bottom:9px;
  border-left:3px solid transparent;position:relative;
}
.msg.unread{border-left-color:var(--accent)}
.msg.call{border-left-color:var(--purple)}
.msg.missed{border-left-color:var(--err)}
.msg-h{display:flex;align-items:center;gap:8px;flex-wrap:wrap}
.who{font-weight:600;font-size:14.5px}
.tag{
  font-size:10.5px;padding:1px 6px;border-radius:4px;
  background:rgba(139,151,168,.15);color:var(--dim);
}
.tag.miss{background:var(--err);color:#fff}
.meta{font-size:11.5px;color:var(--dim);margin-left:auto}
.body{margin-top:7px;font-size:14px;word-break:break-word;white-space:pre-wrap}
.code{
  display:inline-flex;align-items:center;gap:6px;margin-top:9px;
  padding:6px 12px;border-radius:8px;
  background:rgba(245,165,36,.15);color:var(--warn);
  font-size:13px;font-weight:600;cursor:pointer;
}

/* 登录 */
.login{
  min-height:100vh;display:flex;flex-direction:column;
  align-items:center;justify-content:center;padding:24px;
}
.login .logo{width:56px;height:56px;font-size:26px;border-radius:14px;margin-bottom:18px}
.login h2{margin:0 0 6px;font-size:19px}
.login p{margin:0 0 24px;color:var(--dim);font-size:13px;text-align:center}
input[type=password],input[type=text]{
  width:100%;max-width:300px;padding:12px 14px;border-radius:10px;
  border:1px solid var(--border);background:var(--panel);color:var(--text);
  font-size:16px;outline:none;
}
input:focus{border-color:var(--accent)}
.btn{
  width:100%;max-width:300px;padding:12px;margin-top:12px;border:none;
  border-radius:10px;background:var(--accent);color:#fff;font-size:15px;
  font-weight:600;cursor:pointer;
}
.btn:disabled{opacity:.5}
.err{color:var(--err);font-size:13px;margin-top:10px;min-height:18px}

/* 空状态 */
.empty{text-align:center;padding:60px 24px;color:var(--dim)}
.empty div:first-child{font-size:42px;margin-bottom:12px;opacity:.5}

/* 底部操作 */
.fab{
  position:fixed;right:18px;bottom:24px;width:52px;height:52px;border-radius:50%;
  background:var(--accent);color:#fff;border:none;font-size:24px;
  box-shadow:0 4px 16px rgba(76,141,255,.4);cursor:pointer;
  display:flex;align-items:center;justify-content:center;
  bottom:calc(24px + env(safe-area-inset-bottom));
}

/* 发送弹层 */
.sheet{
  position:fixed;inset:0;background:rgba(0,0,0,.6);z-index:100;
  display:none;align-items:flex-end;
}
.sheet.on{display:flex}
.sheet-in{
  background:var(--panel);width:100%;border-radius:16px 16px 0 0;
  padding:20px 16px calc(20px + env(safe-area-inset-bottom));
}
.sheet h3{margin:0 0 14px;font-size:16px}
.sheet textarea{
  width:100%;padding:12px;border-radius:10px;border:1px solid var(--border);
  background:var(--bg);color:var(--text);font-size:15px;min-height:90px;
  resize:none;outline:none;font-family:inherit;
}
.row{display:flex;gap:10px;margin-top:12px}
.row .btn{flex:1;margin:0}
.btn.ghost{background:transparent;border:1px solid var(--border);color:var(--text)}

.toast{
  position:fixed;left:50%;bottom:90px;transform:translateX(-50%);
  background:rgba(0,0,0,.82);color:#fff;padding:10px 18px;border-radius:20px;
  font-size:13px;opacity:0;transition:.25s;pointer-events:none;z-index:200;
}
.toast.on{opacity:1}
</style>
</head>
<body>

<!-- 登录 -->
<div id="login" class="login">
  <div class="logo">✉</div>
  <h2>SMSATBOX</h2>
  <p>请输入访问口令</p>
  <input id="code" type="password" placeholder="访问口令" autocomplete="current-password">
  <button class="btn" id="loginBtn">进入</button>
  <div class="err" id="loginErr"></div>
</div>

<!-- 主界面 -->
<div id="app" style="display:none">
  <header>
    <div class="brand">
      <div class="logo">✉</div>
      <div>
        <div class="brand-t">SMSATBOX</div>
        <div class="brand-s" id="devInfo">连接中…</div>
      </div>
    </div>
    <div class="stats">
      <div><b id="sTotal">0</b>总消息</div>
      <div class="unread"><b id="sUnread">0</b>未读</div>
      <div class="missed"><b id="sMissed">0</b>未接</div>
    </div>
  </header>

  <div class="filters">
    <button class="chip on" data-f="all">全部</button>
    <button class="chip" data-f="sms">短信</button>
    <button class="chip" data-f="call">来电</button>
    <button class="chip" data-f="missed">未接来电</button>
  </div>

  <div class="list" id="list">
    <div class="empty"><div>▭</div><div>加载中…</div></div>
  </div>

  <button class="fab" id="fab">＋</button>
</div>

<!-- 发送弹层 -->
<div class="sheet" id="sheet">
  <div class="sheet-in">
    <h3>发短信</h3>
    <input id="toNum" type="text" placeholder="对方号码" inputmode="tel">
    <textarea id="toBody" placeholder="短信内容" style="margin-top:10px"></textarea>
    <div class="row">
      <button class="btn ghost" id="cancelSend">取消</button>
      <button class="btn" id="doSend">发送</button>
    </div>
  </div>
</div>

<div class="toast" id="toast"></div>

<script>
(function(){
  'use strict';

  var token = localStorage.getItem('smsatbox.token') || '';
  var filter = 'all';
  var allItems = [];

  var $ = function(id){ return document.getElementById(id); };

  function toast(msg){
    var t = $('toast');
    t.textContent = msg;
    t.classList.add('on');
    setTimeout(function(){ t.classList.remove('on'); }, 1800);
  }

  function api(path, opt){
    opt = opt || {};
    opt.headers = opt.headers || {};
    opt.headers['X-Token'] = token;
    return fetch(path, opt).then(function(r){
      if (r.status === 401){ logout(); throw new Error('unauthorized'); }
      return r.json();
    });
  }

  function logout(){
    localStorage.removeItem('smsatbox.token');
    token = '';
    $('app').style.display = 'none';
    $('login').style.display = 'flex';
  }

  // 登录
  $('loginBtn').onclick = function(){
    var code = $('code').value.trim();
    var btn = this;
    btn.disabled = true;
    $('loginErr').textContent = '';

    fetch('/login', {
      method: 'POST',
      headers: {'Content-Type':'application/json'},
      body: JSON.stringify({code: code})
    }).then(function(r){ return r.json(); }).then(function(d){
      if (d.ok){
        token = d.token;
        localStorage.setItem('smsatbox.token', token);
        showApp();
      } else {
        $('loginErr').textContent = d.error || '口令错误';
      }
    }).catch(function(e){
      $('loginErr').textContent = '连接失败：' + e.message;
    }).then(function(){ btn.disabled = false; });
  };

  $('code').addEventListener('keydown', function(e){
    if (e.key === 'Enter') $('loginBtn').click();
  });

  // 主界面
  function showApp(){
    $('login').style.display = 'none';
    $('app').style.display = 'block';
    refresh();
    setInterval(refresh, 15000);   // 15 秒自动刷新
  }

  function refresh(){
    api('/api/status').then(function(s){
      $('sTotal').textContent = s.total || 0;
      $('sUnread').textContent = s.unread || 0;
      $('sMissed').textContent = s.missed || 0;
      $('devInfo').textContent = (function(){
        // 组装设备状态文字：型号 · 运营商 · 信号 · SIM 状态
        var parts = [];
        if (s.model) parts.push(s.model);
        if (s.carrier) parts.push(s.carrier);
        if (s.signalText && s.signalText !== '—') parts.push(s.signalText);

        // SIM 异常时优先显示原因，而不是笼统的「离线」
        if (s.simState && s.simState !== '正常') {
          parts.push('SIM: ' + s.simState);
        } else if (!s.online) {
          parts.push('离线');
        }

        // VoLTE 可用时标出来，用户能知道支持高清通话
        if (s.volte) parts.push('VoLTE');

        return parts.join(' · ') || '未知设备';
      })();
    }).catch(function(){});

    var q = '/api/messages?limit=200';
    if (filter === 'missed') q += '&missed=1';

    api(q).then(function(d){
      allItems = d.items || [];
      render();
    }).catch(function(){});
  }

  function render(){
    var list = $('list');
    var items = allItems;

    if (filter === 'sms') items = items.filter(function(m){ return m.kind === 'sms'; });
    if (filter === 'call') items = items.filter(function(m){ return m.kind === 'call'; });

    if (!items.length){
      list.innerHTML = '<div class="empty"><div>▭</div><div>还没有消息</div></div>';
      return;
    }

    var html = '';
    for (var i = 0; i < items.length; i++){
      var m = items[i];
      var cls = 'msg';
      if (!m.isRead) cls += ' unread';
      if (m.kind === 'call') cls += ' call';
      if (m.outcome === 'Missed') cls += ' missed';

      var tags = '';
      if (m.carrier) tags += '<span class="tag">' + esc(m.carrier) + '</span>';
      if (m.outcome === 'Missed') tags += '<span class="tag miss">未接</span>';

      var body = esc(m.content || '');
      var codeHtml = '';
      if (m.code){
        codeHtml = '<div class="code" data-code="' + esc(m.code) + '">验证码 ' +
                   esc(m.code) + ' · 点击复制</div>';
      }

      html += '<div class="' + cls + '" data-id="' + m.id + '">' +
        '<div class="msg-h">' +
          '<span class="who">' + esc(m.contact || m.number) + '</span>' +
          tags +
          '<span class="meta">' + esc(fmtTime(m.at)) + '</span>' +
        '</div>' +
        '<div class="body">' + body + '</div>' +
        codeHtml +
      '</div>';
    }

    list.innerHTML = html;

    // 验证码点击复制
    list.querySelectorAll('.code').forEach(function(el){
      el.onclick = function(e){
        e.stopPropagation();
        copy(el.dataset.code);
      };
    });

    // 点卡片标已读
    list.querySelectorAll('.msg').forEach(function(el){
      el.onclick = function(){
        var id = el.dataset.id;
        api('/api/markread?id=' + id, {method:'POST'}).then(function(){
          el.classList.remove('unread');
          refresh();
        }).catch(function(){});
      };
    });
  }

  function copy(text){
    if (navigator.clipboard){
      navigator.clipboard.writeText(text).then(function(){
        toast('已复制：' + text);
      }).catch(function(){ fallbackCopy(text); });
    } else {
      fallbackCopy(text);
    }
  }

  function fallbackCopy(text){
    var ta = document.createElement('textarea');
    ta.value = text;
    ta.style.position = 'fixed';
    ta.style.opacity = '0';
    document.body.appendChild(ta);
    ta.select();
    try { document.execCommand('copy'); toast('已复制：' + text); }
    catch(e){ toast('复制失败'); }
    document.body.removeChild(ta);
  }

  function esc(s){
    return String(s == null ? '' : s)
      .replace(/&/g,'&amp;').replace(/</g,'&lt;').replace(/>/g,'&gt;')
      .replace(/"/g,'&quot;').replace(/'/g,'&#39;');
  }

  function fmtTime(iso){
    if (!iso) return '';
    var d = new Date(iso);
    if (isNaN(d)) return '';
    var now = new Date();
    var hm = ('0'+d.getHours()).slice(-2) + ':' + ('0'+d.getMinutes()).slice(-2);
    if (d.toDateString() === now.toDateString()) return hm;
    var y = new Date(now); y.setDate(y.getDate()-1);
    if (d.toDateString() === y.toDateString()) return '昨天 ' + hm;
    return (d.getMonth()+1) + '月' + d.getDate() + '日 ' + hm;
  }

  // 筛选
  document.querySelectorAll('.chip').forEach(function(c){
    c.onclick = function(){
      document.querySelectorAll('.chip').forEach(function(x){ x.classList.remove('on'); });
      c.classList.add('on');
      filter = c.dataset.f;
      refresh();
    };
  });

  // 发送
  $('fab').onclick = function(){ $('sheet').classList.add('on'); };
  $('cancelSend').onclick = function(){ $('sheet').classList.remove('on'); };

  $('doSend').onclick = function(){
    var num = $('toNum').value.trim();
    var body = $('toBody').value.trim();
    if (num.length < 3){ toast('请输入号码'); return; }
    if (!body){ toast('请输入内容'); return; }

    var btn = this;
    btn.disabled = true;

    api('/api/send', {
      method: 'POST',
      headers: {'Content-Type':'application/json'},
      body: JSON.stringify({number: num, content: body})
    }).then(function(d){
      if (d.ok){
        toast('已发送');
        $('sheet').classList.remove('on');
        $('toBody').value = '';
        refresh();
      } else {
        toast('发送失败：' + (d.error || ''));
      }
    }).catch(function(e){
      toast('发送失败：' + e.message);
    }).then(function(){ btn.disabled = false; });
  };

  // 启动
  if (token){
    showApp();
  }
})();
</script>
</body>
</html>
""";
}
