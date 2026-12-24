import { TestBed } from '@angular/core/testing';
import { of } from 'rxjs';
import { OrdersApiService } from '../../core/api/orders-api.service';
import { SecurePhotoPreviewComponent } from './secure-photo-preview.component';

describe('SecurePhotoPreviewComponent', () => {
  it('fetches the photo exactly once without looping and revokes object URL on destroy', () => {
    const blob = new Blob(['fake-jpeg'], { type: 'image/jpeg' });
    const downloadPhoto = vi.fn(() => of(blob));
    const createSpy = vi.spyOn(URL, 'createObjectURL').mockReturnValue('blob:mock-photo-1');
    const revokeSpy = vi.spyOn(URL, 'revokeObjectURL').mockImplementation(() => void 0);

    TestBed.configureTestingModule({
      imports: [SecurePhotoPreviewComponent],
      providers: [{ provide: OrdersApiService, useValue: { downloadPhoto } }],
    });

    const fixture = TestBed.createComponent(SecurePhotoPreviewComponent);
    fixture.componentRef.setInput('orderId', 'order-1');
    fixture.componentRef.setInput('itemId', 'item-1');
    fixture.detectChanges();

    // Flush another change-detection cycle to confirm effect does NOT loop
    fixture.detectChanges();

    expect(downloadPhoto).toHaveBeenCalledTimes(1);
    expect(fixture.componentInstance.objectUrl()).toBe('blob:mock-photo-1');
    const img: HTMLImageElement | null = fixture.nativeElement.querySelector('img');
    expect(img).not.toBeNull();
    expect(img?.getAttribute('src')).toBe('blob:mock-photo-1');

    fixture.destroy();
    expect(revokeSpy).toHaveBeenCalledWith('blob:mock-photo-1');

    createSpy.mockRestore();
    revokeSpy.mockRestore();
  });
});
