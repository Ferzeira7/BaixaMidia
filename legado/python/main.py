"""BaixaMidia: interface desktop simples para baixar e recortar mídia."""

from __future__ import annotations

import os
import re
import shutil
import subprocess
import sys
import threading
from pathlib import Path
import tkinter as tk
from tkinter import filedialog, messagebox
import customtkinter as ctk

try:
    import yt_dlp
except ImportError:
    yt_dlp = None


APP_DIR = Path(__file__).resolve().parent
DEFAULT_OUTPUT = Path.home() / "Downloads" / "BaixaMidia"
QUALITY_OPTIONS = {
    "Melhor disponível": None,
    "2160p (4K)": 2160,
    "1440p": 1440,
    "1080p": 1080,
    "720p": 720,
    "480p": 480,
    "360p": 360,
}
COLORS = {
    "background": "#0B1020",
    "card": "#141D2E",
    "border": "#26344B",
    "input": "#0F1728",
    "accent": "#7868F6",
    "accent_hover": "#6757E8",
    "text": "#F3F5FC",
    "muted": "#A2AEC4",
    "subtle": "#75829B",
    "mint": "#55D6BE",
    "badge": "#18302F",
    "number_bg": "#202B40",
    "button": "#222E45",
    "button_hover": "#303E59",
    "track": "#222D42",
}


def safe_filename(value: str) -> str:
    cleaned = re.sub(r'[<>:"/\\|?*\x00-\x1f]', "_", value).strip(" .")
    return cleaned[:140] or "midia"


class MediaDownloader:
    def __init__(self, root: tk.Tk) -> None:
        self.root = root
        root.title("BaixaMidia")
        root.geometry("720x660")
        root.minsize(640, 600)

        self.url = tk.StringVar()
        self.output_dir = tk.StringVar(value=str(DEFAULT_OUTPUT))
        self.mode = tk.StringVar(value="video")
        self.quality = tk.StringVar(value="Melhor disponível")
        self.audio_format = tk.StringVar(value="mp3")
        self.start_time = tk.StringVar()
        self.end_time = tk.StringVar()
        self.status = tk.StringVar(value="Pronto")
        self.busy = False

        self._configure_theme()

        self._build_ui()
        self._update_mode()
        if yt_dlp is None:
            self._set_status("Instale as dependências com: pip install -r requirements.txt")

    def _build_ui(self) -> None:
        c = COLORS
        outer = ctk.CTkFrame(self.root, fg_color=c["background"], corner_radius=0)
        outer.pack(fill="both", expand=True)
        outer.grid_columnconfigure(0, weight=1)
        outer.grid_rowconfigure(5, weight=1)
        pad = ctk.CTkFrame(outer, fg_color="transparent")
        pad.pack(fill="both", expand=True, padx=30, pady=24)

        # Header
        header = ctk.CTkFrame(pad, fg_color="transparent")
        header.pack(fill="x", pady=(0, 18))
        mark = ctk.CTkLabel(header, text="↓", width=48, height=48, corner_radius=15,
                            fg_color=c["accent"], text_color="#FFFFFF", font=("Segoe UI", 24, "bold"))
        mark.pack(side="left", padx=(0, 14))
        title_box = ctk.CTkFrame(header, fg_color="transparent")
        title_box.pack(side="left", fill="y", expand=True)
        ctk.CTkLabel(title_box, text="BaixaMidia", text_color=c["text"],
                     font=("Segoe UI Semibold", 23)).pack(anchor="w", pady=(1, 0))
        ctk.CTkLabel(title_box, text="Baixe, converta e recorte suas mídias",
                     text_color=c["muted"], font=("Segoe UI", 10)).pack(anchor="w", pady=(1, 0))
        ctk.CTkLabel(header, text="●  PRONTO", corner_radius=12, fg_color=c["badge"],
                     text_color=c["mint"], font=("Segoe UI", 9, "bold"), padx=13, pady=8).pack(side="right")

        # Link card
        source = self._card(pad)
        source.pack(fill="x", pady=(0, 12))
        source_head = ctk.CTkFrame(source, fg_color="transparent")
        source_head.pack(fill="x", pady=(0, 8))
        self._section_title(source_head, "01", "LINK DA MÍDIA")
        ctk.CTkLabel(source_head, text="YOUTUBE  ·  INSTAGRAM  ·  TIKTOK  ·  FACEBOOK",
                     text_color=c["subtle"], font=("Segoe UI", 8, "bold")).pack(side="right")
        ctk.CTkLabel(source, text="Cole o endereço do vídeo ou publicação",
                     text_color=c["muted"], font=("Segoe UI", 10)).pack(anchor="w", pady=(0, 7))
        link_row = ctk.CTkFrame(source, fg_color="transparent")
        link_row.pack(fill="x")
        self.url_entry = ctk.CTkEntry(link_row, textvariable=self.url, height=42, corner_radius=10,
                                      fg_color=c["input"], border_color=c["border"],
                                      text_color=c["text"], placeholder_text="https://…",
                                      placeholder_text_color=c["subtle"], font=("Segoe UI", 10))
        self.url_entry.pack(side="left", fill="x", expand=True, padx=(0, 10))
        self.inspect_button = ctk.CTkButton(link_row, text="↻  Ver qualidades", height=42,
                                            corner_radius=10, fg_color=c["button"], hover_color=c["button_hover"],
                                            text_color=c["text"], font=("Segoe UI Semibold", 10),
                                            command=self.inspect)
        self.inspect_button.pack(side="right")

        # Two balanced option cards
        pair = ctk.CTkFrame(pad, fg_color="transparent")
        pair.pack(fill="x", pady=(0, 12))
        pair.grid_columnconfigure((0, 1), weight=1, uniform="cards")
        fmt = self._card(pair)
        fmt.grid(row=0, column=0, sticky="nsew", padx=(0, 6))
        cut = self._card(pair)
        cut.grid(row=0, column=1, sticky="nsew", padx=(6, 0))

        self._section_title(fmt, "02", "FORMATO")
        self.mode_switch = ctk.CTkSegmentedButton(
            fmt, values=["Vídeo", "Áudio"], height=36, corner_radius=10,
            selected_color=c["accent"], selected_hover_color=c["accent_hover"],
            unselected_color=c["input"], unselected_hover_color=c["button_hover"],
            text_color=c["text"], font=("Segoe UI Semibold", 10), command=self._on_mode_selected,
        )
        self.mode_switch.pack(fill="x", pady=(13, 14))
        self.mode_switch.set("Vídeo")
        ctk.CTkLabel(fmt, text="RESOLUÇÃO MÁXIMA", text_color=c["muted"],
                     font=("Segoe UI", 9, "bold")).pack(anchor="w", pady=(0, 6))
        self.quality_combo = ctk.CTkComboBox(
            fmt, values=list(QUALITY_OPTIONS), variable=self.quality, height=40, corner_radius=10,
            fg_color=c["input"], border_color=c["border"], button_color=c["button"],
            button_hover_color=c["button_hover"], text_color=c["text"],
            dropdown_fg_color=c["card"], dropdown_text_color=c["text"],
            font=("Segoe UI", 10), state="readonly",
        )
        self.quality_combo.pack(fill="x")
        ctk.CTkLabel(fmt, text="FORMATO DO ÁUDIO", text_color=c["muted"],
                     font=("Segoe UI", 9, "bold")).pack(anchor="w", pady=(12, 6))
        self.audio_combo = ctk.CTkComboBox(
            fmt, values=["mp3", "m4a", "wav", "opus"], variable=self.audio_format,
            height=40, corner_radius=10, fg_color=c["input"], border_color=c["border"],
            button_color=c["button"], button_hover_color=c["button_hover"],
            text_color=c["text"], dropdown_fg_color=c["card"], dropdown_text_color=c["text"],
            font=("Segoe UI", 10), state="disabled",
        )
        self.audio_combo.pack(fill="x")
        ctk.CTkLabel(fmt, text="A qualidade final depende da mídia original.",
                     text_color=c["subtle"], font=("Segoe UI", 9)).pack(anchor="w", pady=(8, 0))

        self._section_title(cut, "03", "RECORTE OPCIONAL")
        times = ctk.CTkFrame(cut, fg_color="transparent")
        times.pack(fill="x", pady=(15, 0))
        times.grid_columnconfigure((0, 1), weight=1, uniform="times")
        ctk.CTkLabel(times, text="INÍCIO", text_color=c["muted"],
                     font=("Segoe UI", 9, "bold")).grid(row=0, column=0, sticky="w", padx=(0, 6), pady=(0, 6))
        ctk.CTkLabel(times, text="FIM", text_color=c["muted"],
                     font=("Segoe UI", 9, "bold")).grid(row=0, column=1, sticky="w", padx=(6, 0), pady=(0, 6))
        entry_style = dict(height=40, corner_radius=10, fg_color=c["input"], border_color=c["border"],
                           text_color=c["text"], placeholder_text_color=c["subtle"], font=("Segoe UI", 10))
        ctk.CTkEntry(times, textvariable=self.start_time, placeholder_text="00:00:00", **entry_style).grid(
            row=1, column=0, sticky="ew", padx=(0, 6))
        ctk.CTkEntry(times, textvariable=self.end_time, placeholder_text="00:01:30", **entry_style).grid(
            row=1, column=1, sticky="ew", padx=(6, 0))
        ctk.CTkLabel(cut, text="Informe os dois horários ou deixe ambos vazios.",
                     text_color=c["subtle"], font=("Segoe UI", 9)).pack(anchor="w", pady=(10, 0))

        # Destination and action
        destination = self._card(pad)
        destination.pack(fill="x", pady=(0, 12))
        dest_head = ctk.CTkFrame(destination, fg_color="transparent")
        dest_head.pack(fill="x", pady=(0, 9))
        self._section_title(dest_head, "04", "PASTA DE DESTINO")
        dest_row = ctk.CTkFrame(destination, fg_color="transparent")
        dest_row.pack(fill="x")
        self.output_entry = ctk.CTkEntry(dest_row, textvariable=self.output_dir, height=40,
                                         corner_radius=10, fg_color=c["input"], border_color=c["border"],
                                         text_color=c["text"], font=("Segoe UI", 10))
        self.output_entry.pack(side="left", fill="x", expand=True, padx=(0, 10))
        self.folder_button = ctk.CTkButton(dest_row, text="Escolher pasta", height=40, corner_radius=10,
                                           fg_color=c["button"], hover_color=c["button_hover"],
                                           text_color=c["text"], font=("Segoe UI Semibold", 10),
                                           command=self.choose_folder)
        self.folder_button.pack(side="right")

        self.download_button = ctk.CTkButton(
            pad, text="↓     BAIXAR MÍDIA", height=54, corner_radius=13,
            fg_color=c["accent"], hover_color=c["accent_hover"], text_color="#FFFFFF",
            font=("Segoe UI Semibold", 13), command=self.download,
        )
        self.download_button.pack(fill="x", pady=(0, 12))

        activity = ctk.CTkFrame(pad, fg_color="transparent")
        activity.pack(fill="x", pady=(0, 12))
        self.progress = ctk.CTkProgressBar(activity, height=7, corner_radius=5,
                                           fg_color=c["track"], progress_color=c["mint"])
        self.progress.pack(fill="x", pady=(0, 8))
        self.progress.set(0)
        self.status_label = ctk.CTkLabel(activity, textvariable=self.status, text_color=c["muted"],
                                         font=("Segoe UI", 10), anchor="w")
        self.status_label.pack(fill="x")

        ctk.CTkFrame(pad, height=1, fg_color=c["border"]).pack(fill="x", pady=(0, 10))
        ctk.CTkLabel(
            pad,
            text="FFmpeg é necessário para recortes, extração de áudio e alguns vídeos. Use apenas conteúdo autorizado.",
            text_color=c["subtle"], font=("Segoe UI", 9), anchor="w", wraplength=820,
        ).pack(fill="x")

    def _card(self, parent):
        return ctk.CTkFrame(parent, fg_color=COLORS["card"], corner_radius=15,
                            border_width=1, border_color=COLORS["border"])

    def _section_title(self, parent, number: str, title: str) -> None:
        row = ctk.CTkFrame(parent, fg_color="transparent")
        row.pack(fill="x")
        ctk.CTkLabel(row, text=number, width=26, height=25, corner_radius=8,
                     fg_color=COLORS["number_bg"], text_color=COLORS["mint"],
                     font=("Segoe UI Semibold", 9)).pack(side="left", padx=(0, 9))
        ctk.CTkLabel(row, text=title, text_color=COLORS["text"],
                     font=("Segoe UI Semibold", 10)).pack(side="left")

    def _configure_theme(self) -> None:
        ctk.set_appearance_mode("dark")
        ctk.set_default_color_theme("blue")
        self.root.geometry("900x840")
        self.root.minsize(760, 760)
        self.root.configure(fg_color=COLORS["background"])

    def _update_mode(self) -> None:
        is_video = self.mode.get() == "video"
        self.quality_combo.configure(state="readonly" if is_video else "disabled")
        self.audio_combo.configure(state="disabled" if is_video else "readonly")

    def _on_mode_selected(self, selection: str) -> None:
        self.mode.set("video" if selection == "Vídeo" else "audio")
        self._update_mode()

    def _set_status(self, text: str) -> None:
        self.root.after(0, self.status.set, text)

    def _set_busy(self, busy: bool) -> None:
        self.busy = busy
        def update() -> None:
            state = "disabled" if busy else "normal"
            self.download_button.configure(state=state)
            self.inspect_button.configure(state=state)
            self.url_entry.configure(state=state)
            self.folder_button.configure(state=state)
            self.progress.set(0)
        self.root.after(0, update)

    def _check_ready(self) -> bool:
        if yt_dlp is None:
            messagebox.showerror("Dependência ausente", "Instale as dependências usando o arquivo INICIAR.bat ou pip install -r requirements.txt.")
            return False
        if not self.url.get().strip():
            messagebox.showwarning("Falta o link", "Cole um link para continuar.")
            return False
        return True

    def choose_folder(self) -> None:
        selected = filedialog.askdirectory(initialdir=self.output_dir.get() or str(Path.home()))
        if selected:
            self.output_dir.set(selected)

    def inspect(self) -> None:
        if not self._check_ready() or self.busy:
            return
        link = self.url.get().strip()
        self._set_busy(True)
        self._set_status("Consultando formatos disponíveis…")
        threading.Thread(target=self._inspect_worker, args=(link,), daemon=True).start()

    def _inspect_worker(self, link: str) -> None:
        try:
            opts = {"quiet": True, "no_warnings": True, "skip_download": True, "noplaylist": True}
            with yt_dlp.YoutubeDL(opts) as ydl:
                info = ydl.extract_info(link, download=False)
            title = info.get("title", "Mídia")
            heights = sorted({f.get("height") for f in info.get("formats", []) if f.get("height")}, reverse=True)
            available = ", ".join(f"{height}p" for height in heights[:8]) or "não informada pelo site"
            self.root.after(0, lambda: self._inspect_done(title, available))
        except Exception as exc:
            self.root.after(0, lambda error=exc: self._show_error("Não foi possível consultar", error))
        finally:
            self._set_busy(False)

    def _inspect_done(self, title: str, available: str) -> None:
        self._set_status(f"{title} — qualidades encontradas: {available}")

    def _parse_time(self, value: str) -> float | None:
        value = value.strip()
        if not value:
            return None
        try:
            if ":" in value:
                parts = [float(part) for part in value.split(":")]
                if len(parts) > 3:
                    raise ValueError
                seconds = 0.0
                for part in parts:
                    seconds = seconds * 60 + part
            else:
                seconds = float(value)
            if seconds < 0:
                raise ValueError
            return seconds
        except ValueError as exc:
            raise ValueError("Use segundos ou o formato HH:MM:SS para os tempos do recorte.") from exc

    def download(self) -> None:
        if not self._check_ready() or self.busy:
            return
        try:
            start = self._parse_time(self.start_time.get())
            end = self._parse_time(self.end_time.get())
            if (start is None) != (end is None):
                raise ValueError("Preencha o início e o fim do recorte, ou deixe ambos vazios.")
            if start is not None and end is not None and end <= start:
                raise ValueError("O fim do recorte precisa ser maior que o início.")
        except ValueError as exc:
            messagebox.showerror("Tempo inválido", str(exc))
            return
        config = {
            "url": self.url.get().strip(),
            "folder": self.output_dir.get().strip(),
            "mode": self.mode.get(),
            "quality": QUALITY_OPTIONS[self.quality.get()],
            "audio_format": self.audio_format.get(),
            "start": start,
            "end": end,
        }
        if not config["folder"]:
            messagebox.showwarning("Falta a pasta", "Escolha a pasta onde deseja salvar.")
            return
        self._set_busy(True)
        self._set_status("Preparando o download…")
        threading.Thread(target=self._download_worker, args=(config,), daemon=True).start()

    def _download_worker(self, config: dict) -> None:
        try:
            folder = Path(config["folder"]).expanduser()
            folder.mkdir(parents=True, exist_ok=True)
            template = str(folder / "%(title).180B [%(id)s].%(ext)s")
            options = {
                "outtmpl": template,
                "noplaylist": True,
                "quiet": True,
                "no_warnings": True,
                "progress_hooks": [self._progress_hook],
            }
            bundled = getattr(sys, "_MEIPASS", None)
            if bundled and (Path(bundled) / "ffmpeg.exe").is_file():
                options["ffmpeg_location"] = bundled
            if config["mode"] == "audio":
                options["format"] = "bestaudio/best"
                options["postprocessors"] = [{"key": "FFmpegExtractAudio", "preferredcodec": config["audio_format"]}]
            else:
                height = config["quality"]
                options["format"] = (
                    f"bestvideo[height<={height}]+bestaudio/best[height<={height}]/best[height<={height}]"
                    if height else "bestvideo+bestaudio/best"
                )
                options["merge_output_format"] = "mp4"
            with yt_dlp.YoutubeDL(options) as ydl:
                result = ydl.extract_info(config["url"], download=True)
                downloaded = Path(ydl.prepare_filename(result))
            # yt-dlp may change the container after merging/extracting audio.
            if not downloaded.exists():
                candidates = list(folder.glob(f"*{safe_filename(result.get('id', ''))}*"))
                if candidates:
                    downloaded = max(candidates, key=lambda item: item.stat().st_mtime)
                else:
                    title_prefix = safe_filename(result.get("title", ""))[:40]
                    candidates = [p for p in folder.glob(f"{title_prefix}*") if p.is_file()]
                    if candidates:
                        downloaded = max(candidates, key=lambda item: item.stat().st_mtime)
            if not downloaded.exists():
                raise RuntimeError("O download terminou, mas não encontrei o arquivo gerado.")
            start, end = config["start"], config["end"]
            if start is not None and end is not None:
                self._set_status("Recortando o arquivo…")
                output = downloaded.with_name(f"{downloaded.stem}_cortado{downloaded.suffix}")
                self._trim_file(downloaded, output, start, end, config["mode"] == "audio")
                downloaded.unlink(missing_ok=True)
                downloaded = output
            self.root.after(0, lambda: messagebox.showinfo("Download concluído", f"Arquivo salvo em:\n{downloaded}"))
            self._set_status(f"Concluído: {downloaded.name}")
        except Exception as exc:
            self.root.after(0, lambda error=exc: self._show_error("Falha no download", error))
        finally:
            self._set_busy(False)

    def _progress_hook(self, data: dict) -> None:
        if data.get("status") == "downloading":
            percent = data.get("_percent_str", "").strip()
            speed = data.get("_speed_str", "").strip()
            match = re.search(r"([\d.]+)", percent)
            if match:
                value = min(100.0, float(match.group(1)))
                self.root.after(0, lambda progress=value: self.progress.set(progress / 100))
            self._set_status(f"Baixando… {percent} {('· ' + speed) if speed else ''}")
        elif data.get("status") == "finished":
            self.root.after(0, lambda: self.progress.set(1))
            self._set_status("Download recebido; finalizando arquivo…")

    @staticmethod
    def _trim_file(source: Path, destination: Path, start: float, end: float, is_audio: bool) -> None:
        bundled = getattr(sys, "_MEIPASS", None)
        bundled_ffmpeg = Path(bundled) / "ffmpeg.exe" if bundled else None
        ffmpeg = str(bundled_ffmpeg) if bundled_ffmpeg and bundled_ffmpeg.is_file() else shutil.which("ffmpeg")
        if not ffmpeg:
            raise RuntimeError("O FFmpeg não foi encontrado. Instale-o e adicione ffmpeg ao PATH para recortar arquivos.")
        duration = end - start
        command = [ffmpeg, "-y", "-ss", str(start), "-i", str(source), "-t", str(duration)]
        if is_audio:
            audio_codecs = {
                ".mp3": "libmp3lame",
                ".m4a": "aac",
                ".wav": "pcm_s16le",
                ".opus": "libopus",
            }
            command += ["-vn", "-c:a", audio_codecs.get(destination.suffix.lower(), "aac")]
        else:
            command += ["-c:v", "libx264", "-preset", "fast", "-crf", "20", "-c:a", "aac"]
        command += [str(destination)]
        result = subprocess.run(command, capture_output=True, text=True)
        if result.returncode:
            destination.unlink(missing_ok=True)
            details = result.stderr.strip().splitlines()
            raise RuntimeError(details[-1] if details else "Erro ao recortar mídia com FFmpeg.")

    def _show_error(self, title: str, exc: Exception) -> None:
        message = str(exc)
        self._set_status(f"Erro: {message}")
        messagebox.showerror(title, message)


def main() -> None:
    root = ctk.CTk()
    MediaDownloader(root)
    root.mainloop()


if __name__ == "__main__":
    main()
