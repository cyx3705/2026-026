import {el} from './dom.js';
import {inShell} from './shell-chrome.js';

export function captureCurrentPage(openDialog, win=globalThis) {
  if (inShell(win) && win.oneHistoryShell.capture === true)
    return captureDesktopView(win);
  return captureBrowserTab(openDialog, win);
}

function captureDesktopView(win) {
  const webview = win.chrome.webview;
  const id = Array.from(win.crypto.getRandomValues(new Uint8Array(16)),
    byte => byte.toString(16).padStart(2, '0')).join('');
  return new Promise((resolve, reject) => {
    const cleanup = () => {
      clearTimeout(timer);
      webview.removeEventListener('message', receive);
    };
    const receive = ({data}) => {
      if (data?.oneHistoryCapture !== id) return;
      cleanup();
      if (typeof data.png !== 'string' || !data.png || data.png.length > 4_000_000) {
        reject(new Error(data.error || '桌面板未返回有效的 PNG。'));
        return;
      }
      resolve({success:true, message:'已截取 Aurora 桌面板', data:{png:data.png, method:'desktop-webview'}});
    };
    const timer = setTimeout(() => {
      cleanup();
      reject(new Error('桌面板截图请求超时。'));
    }, 15_000);
    webview.addEventListener('message', receive);
    try {
      webview.postMessage({oneHistoryCapture:id});
    } catch (error) {
      cleanup();
      reject(error);
    }
  });
}

// The browser controls permission to capture the tab that receives the command.
function captureBrowserTab(openDialog, win) {
  const media = win.navigator.mediaDevices;
  if (!media?.getDisplayMedia || !media.setCaptureHandleConfig)
    throw new Error('当前浏览器不支持安全的网页截图');

  const handle = win.crypto.randomUUID();
  const body = el('div');
  body.append(el('p', '请在浏览器的分享菜单选择当前 Aurora 标签页。'));
  const choose = el('button', '选择标签页');
  choose.type = 'button';
  body.append(choose);
  const modal = openDialog('截取 Aurora 网页', body);
  return new Promise((resolve, reject) => {
    let started = false;
    modal.addEventListener('close', () => {
      if (!started) reject(new Error('已取消网页截图'));
    }, {once:true});
    choose.onclick = async () => {
      started = true;
      modal.close();
      let stream;
      const video = el('video');
      try {
        media.setCaptureHandleConfig({ exposeOrigin:true, handle, permittedOrigins:[location.origin] });
        stream = await media.getDisplayMedia({
          video: { displaySurface:'browser' }, audio:false, preferCurrentTab:true,
          selfBrowserSurface:'include', monitorTypeSurfaces:'exclude'
        });
        const track = stream.getVideoTracks()[0];
        const captured = track?.getCaptureHandle?.();
        if (track?.getSettings().displaySurface !== 'browser' || captured?.handle !== handle
            || captured.origin !== location.origin)
          throw new Error('只能截取发起请求的 Aurora 网页');
        video.muted = true;
        video.srcObject = stream;
        await video.play();
        if (!video.videoWidth || !video.videoHeight)
          throw new Error('浏览器未返回可用画面');
        const scale = Math.min(1, 1600 / Math.max(video.videoWidth, video.videoHeight));
        const canvas = el('canvas');
        canvas.width = Math.max(1, Math.round(video.videoWidth * scale));
        canvas.height = Math.max(1, Math.round(video.videoHeight * scale));
        canvas.getContext('2d').drawImage(video, 0, 0, canvas.width, canvas.height);
        const png = canvas.toDataURL('image/png').slice('data:image/png;base64,'.length);
        if (!png || png.length > 4_000_000)
          throw new Error('网页截图超过大小限制');
        resolve({success:true, message:'已截取 Aurora 网页', data:{png, method:'browser-tab'}});
      } catch (error) {
        reject(error);
      } finally {
        for (const track of stream?.getTracks() ?? []) track.stop();
        video.srcObject = null;
        media.setCaptureHandleConfig({handle:'', permittedOrigins:[]});
      }
    };
  });
}
