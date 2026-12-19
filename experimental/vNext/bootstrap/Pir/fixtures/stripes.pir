# A loop that ends early in one half of the picture and at its bound in the other, its carried values drawn as colours.
module stripes

fn @stripe(%limit: u32, %start: u32) -> (u32x2) effect pure {
  %one = const u32 1
  %two = const u32 2
  %sum, %step = loop %i bound 4 carry(%s: u32 = %start, %d: u32 = %one) -> (u32, u32) {
    %first = lt %i, %two
    %delta, %inc = if %first -> (u32, u32) {
      %small = add %d, %one
      yield %d, %small
    } else {
      %twice = mul %d, %two
      %big = add %d, %two
      yield %twice, %big
    }
    %total = add %s, %delta
    %more = lt %d, %limit
    next %total, %inc while %more
  }
  %pair = vec u32x2, %sum, %step
  return %pair
}

fn @stripes(%pixel: float32x4 @frag_coord) -> (float32x4 @location(0)) effect gpu stage fragment {
  %x = extract %pixel, 0
  %split = const float32 40
  %left = lt %x, %split
  %short = const u32 2
  %long = const u32 8
  %limit = select %left, %short, %long
  %a = call @stripe(%limit, %short) -> (u32x2)
  %b = call @stripe(%long, %long) -> (u32x2)
  %red = extract %a, 0
  %green = extract %a, 1
  %blue = extract %b, 0
  %alpha = const u32 255
  %rgb = vec u32x4, %red, %green, %blue, %blue
  %rgba = insert %rgb, 3, %alpha
  %f = convert float32x4, %rgba
  %scale = const float32 255
  %color = div %f, %scale
  return %color
}
