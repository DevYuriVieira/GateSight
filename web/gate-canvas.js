export class GateCanvasRenderer {
  constructor(canvas) {
    this.canvas = canvas;
    this.ctx = canvas.getContext('2d');
    this.frameImage = null;
    this.bbox = null;
    this.label = '';
    this.barrierState = 'Closed';
    this.armAngle = 0;
    this.targetAngle = 0;
    this.animate();
  }

  setFrame(imageDataUrl, bbox, label) {
    this.bbox = bbox;
    this.label = label || '';
    if (!imageDataUrl) {
      return;
    }

    const img = new Image();
    img.onload = () => {
      this.frameImage = img;
    };
    img.src = imageDataUrl;
  }

  setBarrierState(state) {
    this.barrierState = state || 'Closed';
    this.targetAngle = this.barrierState === 'Open' ? -Math.PI * 0.42 : 0;
  }

  animate() {
    this.armAngle += (this.targetAngle - this.armAngle) * 0.16;
    this.draw();
    requestAnimationFrame(() => this.animate());
  }

  draw() {
    const { ctx, canvas } = this;
    const w = canvas.width;
    const h = canvas.height;

    ctx.fillStyle = '#060913';
    ctx.fillRect(0, 0, w, h);

    if (this.frameImage) {
      ctx.drawImage(this.frameImage, 0, 0, w, h);
    } else {
      ctx.fillStyle = '#1e293b';
      ctx.font = '600 15px ui-monospace, monospace';
      ctx.textAlign = 'center';
      ctx.fillText('AWAITING CAMERA FRAME — TRIGGER SIMULATION', w / 2, h / 2);
    }

    if (this.bbox && this.bbox.width > 0 && this.bbox.height > 0) {
      const bx = this.bbox.x * w;
      const by = this.bbox.y * h;
      const bw = this.bbox.width * w;
      const bh = this.bbox.height * h;

      const boxColor = this.barrierState === 'Denied'
        ? '#ef4444'
        : this.barrierState === 'Open'
          ? '#10b981'
          : '#f59e0b';

      ctx.strokeStyle = boxColor;
      ctx.lineWidth = 3;
      ctx.strokeRect(bx, by, bw, bh);

      if (this.label) {
        ctx.font = '700 13px ui-monospace, monospace';
        const textWidth = ctx.measureText(this.label).width + 14;
        ctx.fillStyle = boxColor;
        ctx.fillRect(bx, Math.max(0, by - 24), textWidth, 22);
        ctx.fillStyle = '#0b1120';
        ctx.textAlign = 'left';
        ctx.fillText(this.label, bx + 7, Math.max(15, by - 9));
      }
    }

    // Barrier arm overlay at bottom-left
    const pivotX = 56;
    const pivotY = h - 36;
    ctx.fillStyle = '#334155';
    ctx.fillRect(pivotX - 16, pivotY - 12, 32, 48);

    ctx.save();
    ctx.translate(pivotX, pivotY);
    ctx.rotate(this.armAngle);

    const armColor = this.barrierState === 'Open'
      ? '#10b981'
      : this.barrierState === 'Denied'
        ? '#ef4444'
        : '#f59e0b';

    ctx.fillStyle = armColor;
    ctx.fillRect(0, -6, 170, 12);
    ctx.fillStyle = '#f8fafc';
    for (let x = 18; x < 160; x += 32) {
      ctx.fillRect(x, -6, 12, 12);
    }
    ctx.restore();

    ctx.beginPath();
    ctx.arc(pivotX, pivotY, 8, 0, Math.PI * 2);
    ctx.fillStyle = '#e2e8f0';
    ctx.fill();
  }
}
