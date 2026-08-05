export function create(root) {
    let disposed = false;
    root.dataset.ocrInteractive = "true";
    const preventActivationDefault = event => {
        const isActivationKey = [" ", "Enter"].includes(event.key) &&
            event.target?.matches("[data-ocr-polygon], [data-ocr-element]");
        const isCanvasShortcut = event.target?.matches("[data-ocr-canvas]") &&
            ["ArrowLeft", "ArrowRight", "ArrowUp", "ArrowDown", "+", "=", "-", "0"].includes(event.key);
        if (isActivationKey || isCanvasShortcut) {
            event.preventDefault();
        }
    };
    const dispose = () => {
        if (disposed) {
            return;
        }

        disposed = true;
        observer.disconnect();
        root.removeEventListener("keydown", preventActivationDefault);
        delete root.dataset.ocrInteractive;
    };
    const observer = new MutationObserver(() => {
        if (!root.isConnected) {
            dispose();
        }
    });
    observer.observe(root.ownerDocument, { childList: true, subtree: true });
    root.addEventListener("keydown", preventActivationDefault);

    const ensureAttached = () => {
        if (disposed || !root.isConnected) {
            throw new Error("The OCR workbench is no longer attached to the document.");
        }
    };

    return {
        dispose,

        async readClipboardImage() {
            ensureAttached();
            if (!navigator.clipboard?.read) {
                return { outcome: "unavailable" };
            }

            try {
                const items = await navigator.clipboard.read();
                for (const item of items) {
                    const mediaType = item.types.find(type => type.startsWith("image/"));
                    if (!mediaType) {
                        continue;
                    }

                    const blob = await item.getType(mediaType);
                    const extension = mediaType.split("/")[1]?.replace("jpeg", "jpg") || "png";
                    return {
                        outcome: "success",
                        fileName: `clipboard-image.${extension}`,
                        mediaType,
                        content: DotNet.createJSStreamReference(blob)
                    };
                }

                return { outcome: "no-image" };
            } catch (error) {
                if (error?.name === "NotAllowedError" || error?.name === "SecurityError") {
                    return { outcome: "denied" };
                }

                throw error;
            }
        },

        async download(fileName, mediaType, content) {
            ensureAttached();
            const blob = new Blob([await content.arrayBuffer()], { type: mediaType });
            const url = URL.createObjectURL(blob);
            const anchor = root.ownerDocument.createElement("a");
            anchor.href = url;
            anchor.download = fileName;
            anchor.hidden = true;
            root.appendChild(anchor);
            anchor.click();
            anchor.remove();
            URL.revokeObjectURL(url);
        },

        scrollToElement(elementId) {
            ensureAttached();
            const candidates = root.querySelectorAll("[data-ocr-element]");
            for (const candidate of candidates) {
                if (candidate.dataset.ocrElement === elementId) {
                    candidate.scrollIntoView({ behavior: "smooth", block: "center" });
                    const focusTarget = candidate.querySelector("[data-ocr-pin]") ?? candidate;
                    focusTarget.focus({ preventScroll: true });
                    return;
                }
            }
        },

        measure(element) {
            ensureAttached();
            const bounds = element.getBoundingClientRect();
            return { width: bounds.width, height: bounds.height };
        },

        capturePointer(element, pointerId) {
            ensureAttached();
            element.setPointerCapture(pointerId);
        },

        releasePointer(element, pointerId) {
            ensureAttached();
            if (element.hasPointerCapture(pointerId)) {
                element.releasePointerCapture(pointerId);
            }
        }
    };
}
