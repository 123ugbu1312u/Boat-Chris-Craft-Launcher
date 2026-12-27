import { useEffect, useRef } from 'react';
import { convertFileSrc } from '@tauri-apps/api/core';
import { useWorkspaceActive } from '../bcclWorkspace';
import { useHostAppearance } from './hostAppearance';

// The native child window cannot composite directly over the WPF wallpaper.
export function HostWallpaper() {
  const wall = useHostAppearance()?.wallpaper;
  const active = useWorkspaceActive();
  const player = useRef<HTMLVideoElement>(null);
  useEffect(() => {
    const video = player.current;
    if (!video || !wall) return;
    if (!active) {
      video.pause();
      return;
    }
    const sync = (position: number, timestamp: number) => {
      const duration = video.duration;
      if (!(duration > 0) || video.seeking) return;
      const elapsed = timestamp ? Math.max(0, Date.now() - timestamp) / 1000 : 0;
      const target = (position + elapsed) % duration;
      // Choose the short direction when the two players cross the loop boundary.
      const delta = (target - video.currentTime + duration * 1.5) % duration - duration / 2;
      const drift = Math.abs(delta);
      if (drift > 0.18 || ((!timestamp || video.paused) && drift > 0.016)) {
        video.playbackRate = 1;
        video.currentTime = target;
      } else {
        video.playbackRate = drift < 0.016 ? 1 : 1 + Math.max(-0.08, Math.min(0.08, delta * 1.5));
      }
      if (!timestamp) video.pause();
      else if (video.paused) void video.play().catch(() => {});
    };
    const initial = () => sync(wall.position, wall.playing ? wall.timestamp : 0);
    const onClock = (event: Event) => {
      const [positionMs, timestamp] = (event as CustomEvent<[number, number]>).detail;
      sync(positionMs / 1000, timestamp);
    };
    initial();
    video.addEventListener('loadedmetadata', initial);
    window.addEventListener('bccl-wallpaper-clock', onClock);
    return () => {
      video.removeEventListener('loadedmetadata', initial);
      window.removeEventListener('bccl-wallpaper-clock', onClock);
    };
  }, [wall, active]);
  if (!wall) return null;
  const url = convertFileSrc(wall.path);
  const style = {
    // Only the embedded viewport shares the launcher's wallpaper coordinates.
    left: wall.detached ? 0 : wall.left, top: wall.detached ? 0 : wall.top,
    width: wall.detached ? '100%' : wall.width, height: wall.detached ? '100%' : wall.height,
    opacity: wall.opacity, filter: wall.blur ? `blur(${wall.blur}px)` : undefined,
  };
  return <div className="bccl-wallpaper" aria-hidden="true">
    {wall.video
      ? <video ref={player} src={url} style={style} muted loop playsInline />
      : <div style={{ ...style, backgroundImage: `url("${url}")`,
          backgroundSize: wall.fit === 'tile' ? 'auto' : wall.fit === 'fill' ? '100% 100%' : 'cover',
          backgroundPosition: wall.fit === 'tile' ? 'left top' : 'center' }} />}
  </div>;
}
