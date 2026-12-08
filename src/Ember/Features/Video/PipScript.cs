namespace Ember.Features.Video;

/// <summary>
/// A "Pop out" button shown while the pointer is over a real video. It runs inside web pages, so it talks
/// to nothing: no host messages, no network. The button lives in a closed shadow root that page CSS can't
/// reach, and is styled through the CSSOM so a page's Content Security Policy doesn't block it.
/// </summary>
internal static class PipScript
{
    public const string Source = """
        (() => {
          if (!document.pictureInPictureEnabled || location.hostname === 'ember.newtab') return;
          let box, button, video, timer, x = 0, y = 0, queued = false, over = false;

          const wanted = v => {
            if (v.disablePictureInPicture || v.readyState === 0 || !v.videoWidth || v.ended) return false;
            const r = v.getBoundingClientRect();
            if (r.width < 200 || r.height < 112) return false;
            if (v.muted && (v.loop || r.width < 480)) return false; // muted autoplay previews
            return !v.paused || r.width >= 400;
          };
          // By position, not event target: players cover their video with overlays.
          const videoAt = () => {
            for (const v of document.getElementsByTagName('video')) {
              const r = v.getBoundingClientRect();
              if (x >= r.left && x <= r.right && y >= r.top && y <= r.bottom && wanted(v)) return v;
            }
            return null;
          };
          const hide = () => { over = false; if (box) box.style.setProperty('display', 'none', 'important'); };
          const create = () => {
            box = document.createElement('ember-pip');
            box.style.cssText = 'all:initial!important;position:fixed!important;z-index:2147483647!important;display:none!important;transform:translateX(-50%)!important';
            button = document.createElement('button');
            button.type = 'button';
            button.textContent = '\u29C9 Pop out';
            button.title = 'Picture in picture';
            button.setAttribute('aria-label', 'Picture in picture');
            button.style.cssText = 'font:600 12px "Segoe UI",sans-serif;color:#fff;background:rgba(14,14,18,.85);border:1px solid rgba(255,255,255,.25);border-radius:6px;padding:6px 10px;cursor:pointer;white-space:nowrap';
            for (const type of ['pointerdown', 'pointerup', 'mousedown', 'mouseup', 'dblclick'])
              button.addEventListener(type, e => e.stopPropagation());
            button.addEventListener('click', e => {
              e.preventDefault();
              e.stopPropagation();
              if (!e.isTrusted || !video) return;
              const done = document.pictureInPictureElement === video
                ? document.exitPictureInPicture() : video.requestPictureInPicture();
              done.catch(() => {});
              hide();
            });
            button.addEventListener('mouseenter', () => over = true);
            button.addEventListener('mouseleave', () => over = false);
            box.attachShadow({ mode: 'closed' }).appendChild(button);
          };
          const update = () => {
            queued = false;
            const found = document.fullscreenElement ? null : videoAt();
            if (!found) return hide();
            video = found;
            if (!box) create();
            if (!box.isConnected) document.documentElement.appendChild(box);
            const r = video.getBoundingClientRect();
            box.style.setProperty('left', (r.left + r.width / 2) + 'px', 'important');
            box.style.setProperty('top', (Math.max(r.top, 0) + 10) + 'px', 'important');
            box.style.setProperty('display', 'block', 'important');
            clearTimeout(timer);
            timer = setTimeout(() => { if (!over) hide(); }, 2500);
          };

          addEventListener('mousemove', e => {
            x = e.clientX;
            y = e.clientY;
            if (!queued) { queued = true; requestAnimationFrame(update); }
          }, { capture: true, passive: true });
          // Only scrolls that move the video: a live chat beside it scrolls all the time.
          addEventListener('scroll', e => { if (video && e.target.contains?.(video)) hide(); }, { capture: true, passive: true });
          document.addEventListener('mouseleave', hide);
        })();
        """;
}
