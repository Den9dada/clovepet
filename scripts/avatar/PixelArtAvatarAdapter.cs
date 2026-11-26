using System;
using ClovePet.Core.Avatar;
using ClovePet.Core.Geometry;
using ClovePet.Core.Windowing;
using Godot;

namespace ClovePet.Avatar;

/// <summary>
/// Placeholder programmatic pixel-art Avatar implementing <see cref="IAvatarAdapter"/>.
/// Renders a crisp nearest-neighbor 64x64 pixel cat aligned to a fixed bottom-center Anchor
/// with zero Live2D, Spine, or 3D dependencies.
/// </summary>
public partial class PixelArtAvatarAdapter : Node2D, IAvatarAdapter
{
    private const int SpriteWidth = 64;
    private const int SpriteHeight = 64;

    private Sprite2D? _sprite;
    private PixelAlphaMask _canvasAlphaMask;
    private int _pixelScale = 2;
    private AvatarIntent _currentIntent = new(AvatarPose.Idle, AvatarFacing.Right, AvatarExpression.Neutral);
    private AvatarIntent? _lastRenderedTextureIntent;
    private int _lastRenderedPixelScale = -1;

    public PixelArtAvatarAdapter()
    {
        BaseSpriteSize = new IntSize(SpriteWidth, SpriteHeight);
        BottomCenterAnchor = TightFitWindowLayout.DefaultBottomCenterAnchor;
        _canvasAlphaMask = new PixelAlphaMask(
            TightFitWindowLayout.DefaultLogicalCanvasSize.Width,
            TightFitWindowLayout.DefaultLogicalCanvasSize.Height,
            new bool[TightFitWindowLayout.DefaultLogicalCanvasSize.Width * TightFitWindowLayout.DefaultLogicalCanvasSize.Height]);
    }

    public IntSize BaseSpriteSize { get; }

    public int PixelScale
    {
        get => _pixelScale;
        set
        {
            if (value <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(value), "Pixel scale must be a positive integer.");
            }

            if (_pixelScale == value)
            {
                return;
            }

            _pixelScale = value;
            RebuildVisual();
        }
    }

    public IntPoint BottomCenterAnchor { get; }

    public AvatarIntent CurrentIntent => _currentIntent;

    public override void _Ready()
    {
        _sprite = new Sprite2D
        {
            Name = "PixelCatSprite",
            Centered = false,
            TextureFilter = TextureFilterEnum.Nearest,
        };
        AddChild(_sprite);

        RebuildVisual();
    }

    public void ApplyIntent(AvatarIntent intent)
    {
        ArgumentNullException.ThrowIfNull(intent);
        _currentIntent = intent;
        RebuildVisual();
    }

    public bool IsPointOpaque(IntPoint canvasLocalPoint) =>
        _canvasAlphaMask.IsOpaqueAt(canvasLocalPoint.X, canvasLocalPoint.Y);

    private void RebuildVisual()
    {
        var needsTextureRebuild = _lastRenderedTextureIntent is null
            || _lastRenderedPixelScale != _pixelScale
            || _lastRenderedTextureIntent.Pose != _currentIntent.Pose
            || _lastRenderedTextureIntent.Facing != _currentIntent.Facing
            || _lastRenderedTextureIntent.Expression != _currentIntent.Expression;

        if (needsTextureRebuild)
        {
            var image = RenderPixelCat(_currentIntent);
            UpdateCanvasAlphaMask(image);
            _lastRenderedTextureIntent = _currentIntent;
            _lastRenderedPixelScale = _pixelScale;

            if (_sprite is not null)
            {
                _sprite.Texture = ImageTexture.CreateFromImage(image);
                _sprite.TextureFilter = TextureFilterEnum.Nearest;
            }
        }

        if (_sprite is null)
        {
            return;
        }

        _sprite.Scale = new Vector2(_pixelScale, _pixelScale);

        // Anchor sprite bottom-center to BottomCenterAnchor while pivoting dangling sway around top-center.
        _sprite.Offset = new Vector2(-SpriteWidth / 2f, 0f);
        _sprite.Position = new Vector2(
            BottomCenterAnchor.X,
            BottomCenterAnchor.Y - (SpriteHeight * _pixelScale));
        _sprite.RotationDegrees = (float)_currentIntent.SwayDegrees;
    }

    private void UpdateCanvasAlphaMask(Image spriteImage)
    {
        var canvasWidth = TightFitWindowLayout.DefaultLogicalCanvasSize.Width;
        var canvasHeight = TightFitWindowLayout.DefaultLogicalCanvasSize.Height;
        var mask = new bool[canvasWidth * canvasHeight];

        var drawOriginX = BottomCenterAnchor.X - ((SpriteWidth * _pixelScale) / 2);
        var drawOriginY = BottomCenterAnchor.Y - (SpriteHeight * _pixelScale);

        for (var sy = 0; sy < SpriteHeight; sy++)
        {
            for (var sx = 0; sx < SpriteWidth; sx++)
            {
                if (spriteImage.GetPixel(sx, sy).A <= 0.1f)
                {
                    continue;
                }

                for (var dy = 0; dy < _pixelScale; dy++)
                {
                    var cy = drawOriginY + (sy * _pixelScale) + dy;
                    if (cy < 0 || cy >= canvasHeight)
                    {
                        continue;
                    }

                    for (var dx = 0; dx < _pixelScale; dx++)
                    {
                        var cx = drawOriginX + (sx * _pixelScale) + dx;
                        if (cx < 0 || cx >= canvasWidth)
                        {
                            continue;
                        }

                        mask[(cy * canvasWidth) + cx] = true;
                    }
                }
            }
        }

        _canvasAlphaMask = new PixelAlphaMask(canvasWidth, canvasHeight, mask);
    }

    private static Image RenderPixelCat(AvatarIntent intent)
    {
        var img = Image.CreateEmpty(SpriteWidth, SpriteHeight, false, Image.Format.Rgba8);
        img.Fill(new Color(0, 0, 0, 0));

        var outline = new Color(0.16f, 0.14f, 0.18f, 1f);
        var fur = new Color(0.96f, 0.89f, 0.78f, 1f);
        var furShade = new Color(0.87f, 0.76f, 0.63f, 1f);
        var earPink = new Color(0.95f, 0.67f, 0.70f, 1f);
        var leafGreen = new Color(0.36f, 0.74f, 0.42f, 1f);
        var eyeColor = new Color(0.14f, 0.18f, 0.22f, 1f);

        var yOffset = intent.Pose switch
        {
            AvatarPose.Sit or AvatarPose.Lie or AvatarPose.Sleep => 4,
            AvatarPose.Jump or AvatarPose.Pounce => -4,
            AvatarPose.Hang => 3,
            _ => 0,
        };

        var xOffset = intent.Pose switch
        {
            AvatarPose.ClimbWall => 3,
            AvatarPose.Pounce => 4,
            _ => 0,
        };

        // Torso (resting on bottom row y = 63 when yOffset == 0)
        FillRect(img, 20 + xOffset, 38 + yOffset, 24, 22 - Math.Max(0, yOffset), fur);
        FillRect(img, 20 + xOffset, 52 + yOffset, 24, Math.Max(2, 8 - Math.Max(0, yOffset)), furShade);
        DrawRectOutline(img, 19 + xOffset, 37 + yOffset, 26, 24 - Math.Max(0, yOffset), outline);

        // Paws anchored cleanly to bottom row (y = 60..63) or gripping edge during ClimbWall/Hang
        if (intent.Pose == AvatarPose.ClimbWall)
        {
            FillRect(img, 42 + xOffset, 34, 6, 5, fur);
            FillRect(img, 42 + xOffset, 48, 6, 5, fur);
            DrawRectOutline(img, 41 + xOffset, 33, 8, 7, outline);
            DrawRectOutline(img, 41 + xOffset, 47, 8, 7, outline);
        }
        else if (intent.Pose == AvatarPose.Hang)
        {
            FillRect(img, 22, 14 + yOffset, 6, 5, fur);
            FillRect(img, 36, 14 + yOffset, 6, 5, fur);
            DrawRectOutline(img, 21, 13 + yOffset, 8, 7, outline);
            DrawRectOutline(img, 35, 13 + yOffset, 8, 7, outline);
        }
        else
        {
            FillRect(img, 22 + xOffset, 59, 6, 4, fur);
            FillRect(img, 36 + xOffset, 59, 6, 4, fur);
            DrawRectOutline(img, 21 + xOffset, 58, 8, 6, outline);
            DrawRectOutline(img, 35 + xOffset, 58, 8, 6, outline);
        }

        // Tail
        FillRect(img, 13, 44 + yOffset, 6, 4, furShade);
        FillRect(img, 11, 38 + yOffset, 4, 8, furShade);
        DrawRectOutline(img, 10, 37 + yOffset, 6, 10, outline);

        // Head
        FillRect(img, 18, 16 + yOffset, 28, 22, fur);
        DrawRectOutline(img, 17, 15 + yOffset, 30, 24, outline);

        // Ears
        FillRect(img, 19, 10 + yOffset, 7, 6, fur);
        FillRect(img, 21, 12 + yOffset, 3, 4, earPink);
        DrawRectOutline(img, 18, 9 + yOffset, 9, 7, outline);

        FillRect(img, 38, 10 + yOffset, 7, 6, fur);
        FillRect(img, 40, 12 + yOffset, 3, 4, earPink);
        DrawRectOutline(img, 37, 9 + yOffset, 9, 7, outline);

        // Signature clover sprout on head
        FillRect(img, 31, 11 + yOffset, 2, 4, leafGreen);
        FillRect(img, 28, 9 + yOffset, 3, 3, leafGreen);
        FillRect(img, 33, 9 + yOffset, 3, 3, leafGreen);

        // Eyes & Expression
        if (intent.Pose == AvatarPose.Sleep || intent.Expression == AvatarExpression.Sleepy)
        {
            FillRect(img, 23, 27 + yOffset, 5, 2, eyeColor);
            FillRect(img, 36, 27 + yOffset, 5, 2, eyeColor);
        }
        else if (intent.Expression == AvatarExpression.Happy)
        {
            FillRect(img, 24, 25 + yOffset, 3, 2, eyeColor);
            FillRect(img, 23, 27 + yOffset, 2, 2, eyeColor);
            FillRect(img, 26, 27 + yOffset, 2, 2, eyeColor);

            FillRect(img, 37, 25 + yOffset, 3, 2, eyeColor);
            FillRect(img, 36, 27 + yOffset, 2, 2, eyeColor);
            FillRect(img, 39, 27 + yOffset, 2, 2, eyeColor);
        }
        else
        {
            FillRect(img, 24, 24 + yOffset, 4, 5, eyeColor);
            FillRect(img, 36, 24 + yOffset, 4, 5, eyeColor);
            img.SetPixel(25, 25 + yOffset, Colors.White);
            img.SetPixel(37, 25 + yOffset, Colors.White);
        }

        // Nose & cheeks
        FillRect(img, 31, 29 + yOffset, 2, 2, earPink);
        FillRect(img, 20, 30 + yOffset, 3, 2, earPink);
        FillRect(img, 41, 30 + yOffset, 3, 2, earPink);

        if (intent.Facing == AvatarFacing.Left)
        {
            img.FlipX();
        }

        return img;
    }

    private static void FillRect(Image img, int x, int y, int width, int height, Color color)
    {
        for (var py = y; py < y + height; py++)
        {
            if (py < 0 || py >= SpriteHeight)
            {
                continue;
            }

            for (var px = x; px < x + width; px++)
            {
                if (px < 0 || px >= SpriteWidth)
                {
                    continue;
                }

                img.SetPixel(px, py, color);
            }
        }
    }

    private static void DrawRectOutline(Image img, int x, int y, int width, int height, Color color)
    {
        FillRect(img, x, y, width, 1, color);
        FillRect(img, x, y + height - 1, width, 1, color);
        FillRect(img, x, y, 1, height, color);
        FillRect(img, x + width - 1, y, 1, height, color);
    }
}
