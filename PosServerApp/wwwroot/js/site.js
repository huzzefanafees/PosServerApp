// wwwroot/js/site.js
window.printElementAsPdf = async function (elementId) {
    try {
        console.info("printElementAsPdf: start for element:", elementId);

        const el = document.getElementById(elementId);
        if (!el) {
            console.error("printElementAsPdf: element not found:", elementId);
            alert("Print failed: element not found: " + elementId);
            return;
        }

        // Create a clean clone to remove UI controls that should not be printed.
        const clone = el.cloneNode(true);

        // Remove elements marked with class "no-print" or attribute data-print="no"
        clone.querySelectorAll('.no-print, [data-print="no"]').forEach(n => n.remove());

        // Optional: remove modal-specific classes that may hide content when cloned (e.g., .modal-backdrop)
        // If using Bootstrap modal classes that affect display, you may need to adjust container styles
        // Ensure clone is visible and not hidden
        clone.style.display = "block";
        clone.style.position = "relative";
        clone.style.margin = "0";
        clone.style.left = "-9999px"; // keep it off-screen
        clone.style.top = "-9999px";

        // Append clone to body (offscreen) for rendering
        document.body.appendChild(clone);

        // Use html2canvas/jsPDF if available
        if (typeof html2canvas !== "undefined" && window.jspdf && window.jspdf.jsPDF) {
            try {
                const canvas = await html2canvas(clone, { scale: 2, useCORS: true, logging: false });

                if (!canvas || !canvas.width || !canvas.height) {
                    throw new Error("Canvas rendering failed or produced zero size.");
                }

                const imgData = canvas.toDataURL('image/png');
                const { jsPDF } = window.jspdf;
                const pdf = new jsPDF({ orientation: 'p', unit: 'pt', format: 'a4' });

                const pageWidth = pdf.internal.pageSize.getWidth();
                const pageHeight = pdf.internal.pageSize.getHeight();
                const imgProps = pdf.getImageProperties(imgData);
                const imgWidth = pageWidth;
                const imgHeight = (imgProps.height * imgWidth) / imgProps.width;

                if (imgHeight <= pageHeight) {
                    pdf.addImage(imgData, 'PNG', 0, 0, imgWidth, imgHeight);
                } else {
                    // multi-page slicing
                    const canvasWidth = canvas.width;
                    const canvasHeight = canvas.height;
                    const pxPerPt = canvasWidth / imgWidth;
                    const pagePxHeight = Math.floor(pageHeight * pxPerPt);
                    let position = 0;
                    let first = true;
                    while (position < canvasHeight) {
                        const pageCanvas = document.createElement('canvas');
                        pageCanvas.width = canvasWidth;
                        pageCanvas.height = Math.min(pagePxHeight, canvasHeight - position);
                        const pageCtx = pageCanvas.getContext('2d');
                        pageCtx.drawImage(canvas, 0, position, canvasWidth, pageCanvas.height, 0, 0, canvasWidth, pageCanvas.height);
                        const pageData = pageCanvas.toDataURL('image/png');
                        if (!first) pdf.addPage();
                        pdf.addImage(pageData, 'PNG', 0, 0, imgWidth, (pageCanvas.height * imgWidth) / pageCanvas.width);
                        first = false;
                        position += pagePxHeight;
                    }
                }

                const pdfBlob = pdf.output('blob');
                const url = URL.createObjectURL(pdfBlob);

                const newWin = window.open(url, '_blank', 'noopener');
                if (!newWin) {
                    // popup blocked: force download
                    const a = document.createElement('a');
                    a.href = url;
                    a.download = 'receipt.pdf';
                    document.body.appendChild(a);
                    a.click();
                    a.remove();
                }

                // cleanup: revoke object URL later
                setTimeout(() => { try { URL.revokeObjectURL(url); } catch (e) { } }, 60000);
            } catch (pdfErr) {
                console.error("printElementAsPdf: PDF generation failed:", pdfErr);
                // fallback: print the cloned HTML via new window
                fallbackPrintHtml(clone);
            }
        } else {
            // No html2canvas/jsPDF — fallback to printing cloned HTML
            fallbackPrintHtml(clone);
        }

        // remove the clone from the DOM after a small delay (ensures render has been captured)
        setTimeout(() => {
            try { clone.remove(); } catch (e) { /* ignore */ }
        }, 2000);

        return;

    } catch (err) {
        console.error("printElementAsPdf: unexpected error:", err);
        alert("Print failed: " + (err && err.message ? err.message : err));
    }

    // Helper: fallback printing by opening clone's HTML in new window and calling print
    function fallbackPrintHtml(clonedElement) {
        const printWindow = window.open('', '_blank', 'noopener,noreferrer');
        if (!printWindow) {
            alert("Print failed: popup blocked. Allow popups and try again.");
            return;
        }
        let headHtml = '<meta charset="utf-8">';
        document.querySelectorAll('link[rel="stylesheet"]').forEach(link => headHtml += link.outerHTML);
        document.querySelectorAll('style').forEach(style => headHtml += style.outerHTML);

        printWindow.document.open();
        printWindow.document.write('<!doctype html><html><head>' + headHtml + '</head><body>');
        printWindow.document.write(clonedElement.innerHTML);
        printWindow.document.write('</body></html>');
        printWindow.document.close();

        printWindow.focus();
        setTimeout(() => { try { printWindow.print(); } catch (e) { console.error("printWindow.print failed:", e); } }, 300);
    }
};
